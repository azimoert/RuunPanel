// Determine frontend readiness and perform supported start and stop actions. Compose groups and standalone
// applications use separate ownership checks.

using AIControlPanel.Models;
using System.Diagnostics;

namespace AIControlPanel.Services;

internal sealed partial class StackManager
{
    public ShellProfile Profile { get; set; } = ShellProfile.Defaults()[0];
    private readonly Dictionary<string,Process> _servers = new(StringComparer.OrdinalIgnoreCase);
    private Process? Owned(ShellProfile p) =>
        _servers.TryGetValue(p.FilePath, out var process) && !process.HasExited ? process : null;

    // Determine the status of a profile, including health, running state, and details for display.
    internal async Task<ModuleStatus> ProfileStatusAsync(CancellationToken token)
    {
        var p = Profile;
        ModuleStatus Status(ModuleHealth health, string state, string detail, bool running = false) =>
            new("profile",p.Name,p.Kind,health,state,detail,running);
        if (p.Problem() is string problem) return Status(ModuleHealth.Unknown,"Нужна настройка",problem);
        // LibreChat also runs as a Compose group and has no standalone executable.
        if (p.Libre || p.Compose)
        {
            try
            {
                var states = await GroupStatesAsync(token);
                if (p.Services.Any(s=>states.GetValueOrDefault(s)=="restarting"))
                    return Status(ModuleHealth.Warning,"Перезапуск Docker","Проверьте журнал или остановите группу.",true) with { Restarting=true };
                var count = p.Services.Count(s => states.GetValueOrDefault(s) == "running");
                return Status(count == p.Services.Length ? ModuleHealth.Online : count == 0 ? ModuleHealth.Offline : ModuleHealth.Warning,
                    $"Запущено {count}/{p.Services.Length}",string.Join(", ",p.Services),count > 0) with { PartialGroup=count>0 && count<p.Services.Length };
            }
            catch (Exception ex) when (!token.IsCancellationRequested) { return Status(ModuleHealth.Unknown,"Ошибка Docker",Diagnostics.Explain(ex)); }
        }
        var running = Owned(p) != null || ProcessTreeController.IsExecutableRunning(p.FilePath);
        if (p.Kind == "Open WebUI")
        {
            if (!running && !System.Net.NetworkInformation.IPGlobalProperties.GetIPGlobalProperties().GetActiveTcpListeners().Any(e=>e.Port==p.Port))
                return Status(ModuleHealth.Offline,"Остановлена",p.FilePath);
            var url = $"http://127.0.0.1:{p.Port}";
            try
            {
                using var response = await Http.GetAsync(url+"/health",token);
                if (response.IsSuccessStatusCode && running)
                    return Status(ModuleHealth.Online,"API отвечает",url,true);
                if (!running) return Status(ModuleHealth.Warning,"Порт занят",url);
            }
            catch (Exception) when (!token.IsCancellationRequested) { }
            if (running) return Status(ModuleHealth.Warning,"Ожидание API",url,true);
        }
        return Status(running ? ModuleHealth.Online : ModuleHealth.Offline,
            running ? "Процесс запущен" : "Остановлена",p.FilePath,running);
    }

    // Generate a list of shell steps based on dependencies and stack configuration.
    internal string[] ShellSteps(bool stack)
    {
        var handled = new HashSet<string>();
        if (stack) handled.UnionWith([ShellProfile.ActiveEngine,"comfyui","omniroute"]);
        if (stack || Profile.Dependencies.Contains(ShellProfile.ActiveEngine))
            handled.UnionWith(Engine.Dependencies);
        return Profile.Dependencies.Where(handled.Add).ToArray();
    }

    // Check for port conflicts between the profile, engine, and ComfyUI, throwing an error if found.
    private void CheckPorts(bool stack)
    {
        var engine = stack || Profile.Dependencies.Contains(ShellProfile.ActiveEngine);
        var comfy = stack || Profile.Dependencies.Contains("comfyui") || (engine && Engine.Dependencies.Contains("comfyui"));
        var ports = new List<int>();
        if (engine) ports.Add(Engine.Port);
        if (comfy) ports.Add(int.Parse(HostConfiguration.ComfyPort));
        if (Profile.Libre) ports.AddRange([3080,3000]);
        if (Profile.Kind=="Open WebUI") ports.Add(Profile.Port);
        if (ports.Distinct().Count()!=ports.Count)
            throw new InvalidOperationException("Конфликт портов оболочки, движка или ComfyUI. Проверьте профили.");
    }

    // Start a profile by launching its executable or shell, ensuring it is not already running.
    private async Task<string> StartProfileAsync(CancellationToken token, bool stack = false)
    {
        var p = Profile;
        if (p.Problem() is string problem) throw new InvalidOperationException(problem);
        if (p.Libre || p.Compose) _ = await PlanShellAsync(true, token);
        var already = !p.Libre && !p.Compose && (Owned(p) != null || ProcessTreeController.IsExecutableRunning(p.FilePath));
        if (!already && p.Kind == "Open WebUI" &&
            System.Net.NetworkInformation.IPGlobalProperties.GetIPGlobalProperties().GetActiveTcpListeners().Any(e => e.Port == p.Port))
            throw new InvalidOperationException($"Порт {p.Port} уже занят. Измените порт в профиле.");
        CheckPorts(stack);
        if (!stack) foreach (var id in ShellSteps(false))
        {
            if (id==ShellProfile.ActiveEngine) await StartEngineAsync(token);
            else await EnsureSharedAsync(id,p.Name,token);
        }
        if (p.Libre || p.Compose) return await ControlShellAsync(true, token);
        if (already) return $"{p.Name} уже запущена.";
        var info = new ProcessStartInfo(p.FilePath) { UseShellExecute=false, WorkingDirectory=Path.GetDirectoryName(p.FilePath)! };
        if (p.Kind == "Open WebUI")
        {
            info.CreateNoWindow = true;
            info.WorkingDirectory = p.Data;
            info.Environment["DATA_DIR"] = p.Data;
            foreach (var arg in new[]{"serve","--host","127.0.0.1","--port",p.Port.ToString()}) info.ArgumentList.Add(arg);
        }
        var started = Process.Start(info) ?? throw new InvalidOperationException("Не удалось запустить "+p.Name);
        if (p.Kind == "Open WebUI")
        {
            if (_servers.Remove(p.FilePath,out var previous)) previous.Dispose();
            _servers[p.FilePath] = started;
        }
        else started.Dispose();
        return $"Запрошен запуск · {p.Name}";
    }

    // Stop a profile by killing its process tree or shell, ensuring it fully terminates.
    private async Task<string> StopProfileAsync(CancellationToken token)
    {
        var p = Profile;
        if (p.Libre || p.Compose) return await ControlShellAsync(false,token);
        if (p.Kind == "Open WebUI" && Owned(p) is { } server)
        {
            server.Kill(entireProcessTree:true);
            await server.WaitForExitAsync(token).WaitAsync(TimeSpan.FromSeconds(10),token);
        }
        else if (p.Kind == "Desktop")
        {
            foreach (var process in Process.GetProcessesByName(Path.GetFileNameWithoutExtension(p.FilePath)))
            {
                using (process)
                    if (process.MainWindowHandle != IntPtr.Zero && ProcessTreeController.IsExpectedExecutable(process.Id,p.FilePath))
                        process.CloseMainWindow();
            }
            for (int i=0; i<10 && ProcessTreeController.IsExecutableRunning(p.FilePath); i++) await Task.Delay(300,token);
        }
        if (ProcessTreeController.IsExecutableRunning(p.FilePath))
            throw new InvalidOperationException($"Закройте {p.Name} в самом приложении или через трей. Процесс не завершён принудительно.");
        return $"{p.Name} · остановлена.";
    }

    // Run Docker Compose commands for a profile, resolving the Docker executable path first.
    private Task<CommandResult> ProfileComposeAsync(string[] args, CancellationToken token)
    {
        if (Profile.Libre) return RunComposeAsync(args, token);
        if (!Profile.Compose || !File.Exists(Profile.FilePath)) throw new InvalidOperationException("Проверьте файл Compose.");
        var docker = ResolveDockerExecutable(out var issue);
        if (issue != null) throw new InvalidOperationException(issue);
        return ProcessRunner.RunAsync(docker, ["compose","-f",Profile.FilePath,..args],
            Path.GetDirectoryName(Profile.FilePath),TimeSpan.FromSeconds(35),token);
    }
}
