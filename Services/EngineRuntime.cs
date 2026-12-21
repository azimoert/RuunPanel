// Check engine identity and readiness before sending control commands. Local processes and server-managed
// models require different start and stop procedures.

using System.Diagnostics;
using System.Net.Http;
using System.Net.NetworkInformation;
using System.Text.Json;
using AIControlPanel.Models;

namespace AIControlPanel.Services;

internal sealed partial class StackManager
{
    public EngineProfile Engine { get; set; } = EngineCatalog.Defaults().Active;
    private readonly Dictionary<int,Process> _ollama = new();
    private static readonly HttpClient EngineHttp = new(new HttpClientHandler { AllowAutoRedirect=false, UseProxy=false })
        { Timeout=TimeSpan.FromSeconds(3), MaxResponseContentBufferSize=4*1024*1024 };

    // Extract model names from JSON based on engine type and loaded status.
    internal static string[] LoadedModels(string kind,string json)
    {
        using var doc=JsonDocument.Parse(json);
        if (kind==EngineProfile.Kobold) return ReadModel(doc.RootElement) is string name ? [name] : [];
        var models=doc.RootElement.GetProperty("models").EnumerateArray();
        return models.Where(m=>kind==EngineProfile.Ollama ||
            (m.GetProperty("type").GetString()=="llm" && m.GetProperty("loaded_instances").GetArrayLength()>0))
            .Select(m=>m.GetProperty(kind==EngineProfile.Studio ? "key" : "name").GetString() ?? "")
            .Where(s=>!string.IsNullOrWhiteSpace(s)).ToArray();
    }

    // Check whether a local listener already occupies the requested port.
    private static bool Listening(int port) => IPGlobalProperties.GetIPGlobalProperties()
        .GetActiveTcpListeners().Any(e=>e.Port==port);

    // Determine engine status by checking if it is running or listening on the port.
    internal async Task<ModuleStatus> ReadEngineAsync(CancellationToken token)
    {
        var p=Engine;
        ModuleStatus Status(ModuleHealth health,string state,string detail,bool running=false) =>
            new(p.ModuleId,"LLM-движок",p.Name+" · "+p.Port,health,state,detail,running);
        var listening=Listening(p.Port);
        if (listening && p.Kind==EngineProfile.Kobold)
        {
            var pid=await SafeFindListenerPidAsync(p.Port,token);
            if (pid==null || !ProcessTreeController.IsExpectedExecutable(pid.Value,p.Location))
                return Status(ModuleHealth.Warning,"Порт занят",$"Порт {p.Port} · владелец не подтверждён как {p.Name}.");
        }
        if (listening)
        {
            try
            {
                var json=await EngineHttp.GetStringAsync(p.BaseUrl+p.ApiPath,token);
                var models=LoadedModels(p.Kind,json);
                if (models.Length==0)
                    return Status(ModuleHealth.Warning,"Сервер доступен","Нет загруженной модели · "+p.BaseUrl,true);
                return Status(ModuleHealth.Online,"Модель загружена",string.Join(", ",models.Take(4))+" · "+p.BaseUrl,true);
            }
            catch(Exception ex) when (!token.IsCancellationRequested)
            {
                return Status(ModuleHealth.Warning,"API не подтверждён",p.BaseUrl+p.ApiPath+" · "+Diagnostics.Explain(ex),
                    p.Kind==EngineProfile.Kobold || OwnedOllama(p)!=null);
            }
        }
        if (!File.Exists(p.Location)) return Status(ModuleHealth.Unknown,"Нужна настройка","Файл не найден · "+p.Location);
        if (OwnedOllama(p)!=null || (p.Kind==EngineProfile.Kobold && ProcessTreeController.IsExecutableRunning(p.Location)))
            return Status(ModuleHealth.Warning,"Ожидание API","Процесс работает · "+p.BaseUrl,true);
        return Status(ModuleHealth.Offline,"Остановлен",p.Location);
    }

    // Limit process management to the recognized Ollama instance.
    private Process? OwnedOllama(EngineProfile p) =>
        p.Kind==EngineProfile.Ollama && _ollama.TryGetValue(p.Port,out var process) && !process.HasExited &&
        ProcessTreeController.IsExpectedExecutable(process.Id,p.Location) ? process : null;

    // Run LM Studio command and throw error if it fails with output details.
    private async Task<string> StudioCommandAsync(string[] args,CancellationToken token)
    {
        Engine.RequireFile();
        var result=await ProcessRunner.RunAsync(Engine.Location,args,Path.GetDirectoryName(Engine.Location),TimeSpan.FromSeconds(30),token);
        if (!result.Succeeded) throw new InvalidOperationException("LM Studio · "+result.CombinedOutput);
        return result.StandardOutput;
    }
    // Parse JSON output to retrieve the current port used by LM Studio.
    private async Task<int?> StudioPortAsync(CancellationToken token)
    {
        using var json=JsonDocument.Parse(await StudioCommandAsync(["server","status","--json","--quiet"],token));
        return json.RootElement.GetProperty("running").GetBoolean() ? json.RootElement.GetProperty("port").GetInt32() : null;
    }

    // Verify engine can start by checking port availability and dependencies.
    private async Task<bool> VerifyEngineStartAsync(CancellationToken token)
    {
        var p=Engine;
        p.RequireFile();
        if (Listening(p.Port))
        {
            var status=await ReadEngineAsync(token);
            if (!status.IsRunning) throw new InvalidOperationException("Порт занят или API не подтверждён · "+p.Port);
            return false;
        }
        if (OwnedOllama(p)!=null) return false;
        if (p.Kind==EngineProfile.Kobold)
        {
            if (ProcessTreeController.IsExecutableRunning(p.Location))
                throw new InvalidOperationException("KoboldCpp уже работает без подтверждённого порта. Проверьте окно запуска.");
            _=KoboldArguments();
        }
        if (p.Kind==EngineProfile.Studio && await StudioPortAsync(token) is int existing)
            throw new InvalidOperationException($"LM Studio уже использует порт {existing}. Проверьте профиль.");
        return true;
    }

    // Start the engine with dependencies and throw error if it fails to run.
    private async Task<string> StartEngineAsync(CancellationToken token,bool stack=false)
    {
        var p=Engine;
        if (p.Dependencies.Contains("comfyui") && p.Port.ToString()==HostConfiguration.ComfyPort)
            throw new InvalidOperationException("Порты движка и ComfyUI совпадают.");
        var start=await VerifyEngineStartAsync(token);
        if (!stack) foreach (var id in p.Dependencies)
        {
            await EnsureSharedAsync(id,p.Name,token);
        }
        if (!start) return p.Name+" · запуск уже выполнен или запрошен.";
        switch(p.Kind)
        {
            case EngineProfile.Kobold:
                await StartKoboldAsync(token);
                return Preferred==null && KoboldLaunch.Preset==ModuleViewModel.Manual ? "Запрошено окно KoboldCpp." : $"Запрошен запуск {p.Name}.";
            case EngineProfile.Studio:
                await StudioCommandAsync(["server","start","--bind","127.0.0.1","--port",p.Port.ToString()],token);
                break;
            case EngineProfile.Ollama:
                var info=new ProcessStartInfo(p.Location) { UseShellExecute=false,CreateNoWindow=true,WorkingDirectory=Path.GetDirectoryName(p.Location)! };
                info.ArgumentList.Add("serve");
                info.Environment["OLLAMA_HOST"]="127.0.0.1:"+p.Port;
                var process=Process.Start(info) ?? throw new InvalidOperationException("Не удалось запустить Ollama.");
                if (_ollama.Remove(p.Port,out var old)) old.Dispose();
                _ollama[p.Port]=process;
                break;
            default: throw new InvalidOperationException("Неизвестный тип движка.");
        }
        for(var i=0;i<30 && !Listening(p.Port);i++) await Task.Delay(300,token);
        var result=await ReadEngineAsync(token);
        if (!result.IsRunning) throw new InvalidOperationException(p.Name+" · "+result.State+" · "+result.Detail);
        if (Preferred!=null) return await ChangeServerModelAsync(Preferred,true,token);
        return p.Name+" · "+result.State+" · "+result.Detail;
    }

    // Verify engine can stop by checking if it is running and owns the port.
    private async Task VerifyEngineStopAsync(CancellationToken token)
    {
        var p=Engine;
        if (!Listening(p.Port)) return;
        if (p.Kind==EngineProfile.Ollama && OwnedOllama(p)==null)
            throw new InvalidOperationException("Внешний сервер Ollama не будет остановлен. Сначала закройте его в трее или исходной консоли.");
        if (p.Kind==EngineProfile.Studio && await StudioPortAsync(token)!=p.Port)
            throw new InvalidOperationException("LM Studio не подтвердила порт профиля.");
        if (p.Kind==EngineProfile.Kobold && !(await ReadEngineAsync(token)).IsRunning)
            throw new InvalidOperationException("Владелец порта не подтверждён как KoboldCpp.");
    }

    // Stop the engine and ensure the port is no longer occupied.
    private async Task<string> StopEngineAsync(CancellationToken token)
    {
        var p=Engine;
        if (p.Kind==EngineProfile.Kobold)
        {
            if (!Listening(p.Port) && ProcessTreeController.IsExecutableRunning(p.Location))
                throw new InvalidOperationException("KoboldCpp не слушает порт профиля. Закройте его окно вручную.");
            await ProcessTreeController.StopListenerTreeAsync(p.Port,p.Location,token);
        }
        else if (p.Kind==EngineProfile.Studio)
        {
            if (!Listening(p.Port)) return p.Name+" · порт свободен.";
            if (await StudioPortAsync(token)!=p.Port)
                throw new InvalidOperationException("LM Studio не подтвердила порт профиля. Остановка отменена.");
            await StudioCommandAsync(["server","stop"],token);
        }
        else if (OwnedOllama(p) is { } process)
        {
            process.Kill(entireProcessTree:true);
            await process.WaitForExitAsync(token).WaitAsync(TimeSpan.FromSeconds(10),token);
        }
        else if (Listening(p.Port))
            throw new InvalidOperationException("Ollama запущена вне текущего сеанса. Закройте её через трей или исходную консоль.");
        for(var i=0;i<30 && Listening(p.Port);i++) await Task.Delay(300,token);
        if (Listening(p.Port)) throw new InvalidOperationException($"Порт {p.Port} остался занят.");
        return p.Name+" · порт сервера свободен.";
    }

    // Ensure shared module is running or start it if it is not.
    private async Task EnsureSharedAsync(string id,string owner,CancellationToken token)
    {
        var status=await ReadModuleAsync(id,token);
        if (status.Health==ModuleHealth.Unknown || (!status.IsRunning && status.Health==ModuleHealth.Warning))
            throw new InvalidOperationException(status.Detail);
        if (status.IsRunning) return;
        EngineOutput?.Invoke(owner,"Запуск зависимости · "+status.Title);
        await StartModuleAsync(id,token);
    }
}
