// Collect dashboard state and coordinate local modules. Runtime-specific partial files share the active
// profiles, process checks and cancellation signals.

using System.Diagnostics;
using System.Globalization;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using AIControlPanel.Models;

namespace AIControlPanel.Services;

internal sealed partial class StackManager
{
    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(3) };
    // Validate that the specified module ID matches the active target or throw an error if it doesn't.
    internal void RequireActiveTarget(string id)
    {
        if ((id is "engine" or "koboldcpp" && id!=Engine.ModuleId) ||
            ((id=="profile" || id==ShellGroup.LibreChat.Id) && id!=Profile.Group.Id) ||
            (!Profile.Libre && ShellGroup.LibreChat.Contains(id)))
            throw new InvalidOperationException("Профиль изменился. Обновите обзор и повторите команду.");
    }
    private readonly SystemMetricsService _metrics = new();
    public (bool Console, string? Preset) KoboldLaunch { get; set; }
    public (bool Console, int Preset) ComfyLaunch { get; set; }

    // Return the status of a module based on its ID by routing to the appropriate status method.
    public async Task<ModuleStatus> ReadModuleAsync(string id, CancellationToken token) => id switch
    {
        "profile" => await ProfileStatusAsync(token),
        "koboldcpp" or "engine" => await ReadEngineAsync(token),
        "comfyui" => (await ReadComfyAsync(token)).Module,
        "n8n" => await ReadN8nAsync(token),
        "omniroute" => await ReadOmniRouteAsync(token),
        _ => await BuildDockerModuleAsync(GetDockerModule(id), await ReadDockerServicesAsync(token), token)
    };

    // Fetch the current state of all dashboard modules and metrics asynchronously.
    public async Task<DashboardSnapshot> ReadDashboardAsync(CancellationToken cancellationToken = default)
    {
        var dockerTask = ReadDockerServicesAsync(cancellationToken);
        var engineTask = ReadEngineAsync(cancellationToken);
        var comfyTask = ReadComfyAsync(cancellationToken);
        var n8nTask = ReadN8nAsync(cancellationToken);
        var omniRouteTask = ReadOmniRouteAsync(cancellationToken);
        var metricsTask = _metrics.ReadAsync(cancellationToken);
        await Task.WhenAll(dockerTask, engineTask, comfyTask, omniRouteTask, n8nTask, metricsTask);

        var docker = dockerTask.Result;
        var engine = engineTask.Result;
        var comfy = comfyTask.Result;
        var dockerModules = await Task.WhenAll(HostConfiguration.DockerModules.Where(d => Profile.Libre || d.Id == "stt-local").Select(definition => BuildDockerModuleAsync(definition, docker, cancellationToken)));
        var modules = new List<ModuleStatus> { engine, comfy.Module, omniRouteTask.Result, n8nTask.Result };
        modules.AddRange(dockerModules);
        if (!Profile.Libre) modules.Add(await ProfileStatusAsync(cancellationToken));

        var keyOnline = new[] { engine, comfy.Module, modules.First(x => x.Id == (Profile.Libre ? "librechat-api" : "profile")) }.Count(x => x.IsRunning && x.Health is ModuleHealth.Online or ModuleHealth.Busy);
        var stackRunning = dockerModules.Count(x => x.IsRunning && !x.Restarting);
        var stackExpected = dockerModules.Length;
        var summary = keyOnline == 3 ? "Ядро ИИ работает" : keyOnline == 0 ? "Нет готовых основных модулей" : "Ядро ИИ работает частично";
        var summaryDetail = $"Готовы основные модули: {keyOnline}/3 · {(Profile.Libre ? $"Docker-сервисы: {stackRunning}/{stackExpected}" : Profile.Name)} · Проверка {DateTimeOffset.Now:HH:mm:ss}";
        return new DashboardSnapshot(modules,metricsTask.Result,summary,summaryDetail)
        {
            ComfyCuda=comfy.Cuda,
            RunningContainers=docker.Error==null ? docker.Services.Values.Count(x=>x.State.Equals("running",StringComparison.OrdinalIgnoreCase)) : null,
            LastTokensPerSecond=engine.Health==ModuleHealth.Online && Engine.Kind==EngineProfile.Kobold
                ? await ReadSpeedAsync(Engine,cancellationToken) : null
        };
    }

    // Route startup to the selected module's runtime after validating the target.
    public async Task<string> StartModuleAsync(string id, CancellationToken cancellationToken = default)
    {
        RequireActiveTarget(id);
        if (id == Profile.Group.Id) return await StartProfileAsync(cancellationToken);
        if (ShellGroup.LibreChat.Contains(id)) return await ControlShellAsync(true, cancellationToken, GetDockerModule(id).Service);
        switch (id)
        {
            case "koboldcpp":
            case "engine":
                return await StartEngineAsync(cancellationToken);
            case "comfyui":
                await StartComfyAsync(cancellationToken);
                return "Запуск ComfyUI запрошен.";
            case "n8n":
                return await ControlN8nAsync("start", cancellationToken);
            case "omniroute":
                var omniStart = await RunOmniRouteComposeAsync(["start", "redis", "omniroute"], cancellationToken);
                EnsureCommandSucceeded(omniStart, "Запуск OmniRoute");
                return "Запуск OmniRoute и Redis выполнен.";
            default:
                var definition = GetDockerModule(id);
                var services = definition.StartDependencies.Append(definition.Service).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
                var result = await RunComposeAsync(["start", .. services], cancellationToken);
                EnsureCommandSucceeded(result, "Запуск Docker-сервиса");
                return $"Запуск Docker-сервиса «{definition.Title}» выполнен.";
        }
    }

    // A stack approval applies only to the observed queue IDs.
    private async Task<string> StopComfyAsync(bool interruptComfyQueue,CancellationToken cancellationToken,StackStep? expected=null)
    {
        var comfy = await ReadComfyAsync(cancellationToken);
        if(expected!=null && (comfy.ActiveQueueCount!=expected.Queue || comfy.QueueIds!=expected.QueueIds)) throw new InvalidOperationException("Очередь ComfyUI изменилась.");
        if (comfy.ActiveQueueCount < 0 && comfy.Module.IsRunning && !interruptComfyQueue)
            throw new InvalidOperationException("[QUEUE_UNKNOWN] Состояние очереди не подтверждено. Повторите после проверки ComfyUI.");
        if (comfy.ActiveQueueCount > 0)
        {
            if (!interruptComfyQueue)
                throw new InvalidOperationException("[QUEUE_BUSY] В ComfyUI есть выполняемое или ожидающее задание. Подтвердите остановку с прерыванием очереди.");
            await InterruptComfyAsync(cancellationToken);
        }
        await ProcessTreeController.StopListenerTreeAsync(int.Parse(HostConfiguration.ComfyPort, CultureInfo.InvariantCulture), HostConfiguration.ComfyPython, cancellationToken);
        return "ComfyUI остановлен.";
    }

    // Dispatch shutdown to the active runtime or its Compose service.
    public async Task<string> StopModuleAsync(string id, bool interruptComfyQueue = false, CancellationToken cancellationToken = default)
    {
        RequireActiveTarget(id);
        if (id == Profile.Group.Id) return await StopProfileAsync(cancellationToken);
        if (ShellGroup.LibreChat.Contains(id)) return await ControlShellAsync(false, cancellationToken, GetDockerModule(id).Service);
        switch (id)
        {
            case "koboldcpp":
            case "engine":
                return await StopEngineAsync(cancellationToken);
            case "comfyui":
                return await StopComfyAsync(interruptComfyQueue,cancellationToken);
            case "n8n":
                return await ControlN8nAsync("stop", cancellationToken);
            case "omniroute":
                var omniStop = await RunOmniRouteComposeAsync(["stop", "omniroute", "redis"], cancellationToken);
                EnsureCommandSucceeded(omniStop, "Остановка OmniRoute");
                return "Остановлены OmniRoute и его Redis. Данные и конфигурация сохранены.";
            default:
                var definition = GetDockerModule(id);
                var result = await RunComposeAsync(["stop", definition.Service], cancellationToken);
                EnsureCommandSucceeded(result, "Остановка Docker-сервиса");
                return $"Docker-сервис «{definition.Title}» остановлен.";
        }
    }

    // Route the restart through the selected runtime's lifecycle commands.
    public async Task<string> RestartModuleAsync(string id, bool interruptComfyQueue = false, CancellationToken cancellationToken = default)
    {
        RequireActiveTarget(id);
        if (id == Profile.Group.Id)
        {
            await StopProfileAsync(cancellationToken);
            return await StartProfileAsync(cancellationToken);
        }
        if (id is "koboldcpp" or "engine")
        {
            Engine.RequireFile();
            if (Engine.Kind==EngineProfile.Kobold) _=KoboldArguments();
            await StopEngineAsync(cancellationToken);
            return await StartEngineAsync(cancellationToken);
        }
        if (id == "comfyui")
        {
            PathDiagnostics.Require(PathDiagnostics.Comfy());
            await StopModuleAsync(id, interruptComfyQueue, cancellationToken);
            await WaitForPortClosedAsync(int.Parse(HostConfiguration.ComfyPort, CultureInfo.InvariantCulture), cancellationToken);
            return await StartModuleAsync(id, cancellationToken);
        }

        if (id == "n8n") return await ControlN8nAsync("restart", cancellationToken);
        if (id == "omniroute")
        {
            var stopped = await RunOmniRouteComposeAsync(["restart", "redis", "omniroute"], cancellationToken);
            EnsureCommandSucceeded(stopped, "Перезапуск OmniRoute");
            return "OmniRoute и Redis перезапущены.";
        }

        var definition = GetDockerModule(id);
        var result = await RunComposeAsync(["restart", definition.Service], cancellationToken);
        EnsureCommandSucceeded(result, "Перезапуск Docker-сервиса");
        return $"Docker-сервис «{definition.Title}» перезапущен.";
    }

    // Release ComfyUI memory by verifying the process owner and clearing models and cache.
    public async Task<string> ReleaseComfyMemoryAsync(CancellationToken cancellationToken = default)
    {
        var listener=await ProcessTreeController.FindListenerPidAsync(8188,cancellationToken);
        if(listener is not int pid || !ProcessTreeController.IsExpectedExecutable(pid,HostConfiguration.ComfyPython))
            throw new InvalidOperationException("Владелец порта ComfyUI не подтверждён.");
        var snapshot = await ReadComfyAsync(cancellationToken);
        if (snapshot.Module.State == "Порт занят") throw new InvalidOperationException(snapshot.Module.Detail);
        if (!snapshot.Module.IsRunning)
            throw new InvalidOperationException("[API_UNAVAILABLE] ComfyUI не отвечает на порту 8188.");
        if (snapshot.ActiveQueueCount < 0) throw new InvalidOperationException("[QUEUE_UNKNOWN] Состояние очереди не подтверждено. " + snapshot.Module.Detail);
        if (snapshot.ActiveQueueCount > 0)
            throw new InvalidOperationException("[QUEUE_BUSY] Сначала дождитесь пустой очереди ComfyUI. Видеопамять не освобождена.");

        if(await ProcessTreeController.FindListenerPidAsync(8188,cancellationToken)!=pid)
            throw new InvalidOperationException("Сервер ComfyUI сменился. Повторите проверку.");
        using var request = new HttpRequestMessage(HttpMethod.Post, "http://127.0.0.1:8188/free")
        {
            Content = new StringContent("{\"unload_models\":true,\"free_memory\":true}", Encoding.UTF8, "application/json")
        };
        using var response = await GenerationHttp.SendAsync(request, cancellationToken);
        if (!response.IsSuccessStatusCode)
            throw new InvalidOperationException($"ComfyUI /free · {Diagnostics.Http((int)response.StatusCode)}");

        await Task.Delay(900, cancellationToken);
        var after = await ReadComfyAsync(cancellationToken);
        var detail = after.FreeVram is { } free ? $" Сейчас свободно {FormatGiB(free)} GiB VRAM." : "";
        return $"ComfyUI выгрузил свои модели и очистил кэш узлов.{detail}";
    }

    // Generate KoboldCpp launch arguments based on the selected preset or configuration file.
    private string[] KoboldArguments()
    {
        PathDiagnostics.Require(PathDiagnostics.Check("KoboldCpp", Engine.Location));
        if (Preferred!=null) return DirectArguments(Engine,Preferred);
        var preset = KoboldLaunch.Preset ?? throw new InvalidOperationException("[PRESET_MISSING] Выберите пресет KoboldCpp.");
        string[] endpoint = ["--host", "127.0.0.1", "--port", Engine.Port.ToString(CultureInfo.InvariantCulture)];
        if (preset == ModuleViewModel.Manual) return ["--showgui", .. endpoint];
        if (preset.EndsWith(".kcpps", StringComparison.OrdinalIgnoreCase) && Path.GetFileName(preset) == preset)
        {
            var path = Path.Combine(Path.GetDirectoryName(Engine.Location)!, preset);
            PathDiagnostics.Require(PathDiagnostics.Preset(path));
            using var config=JsonDocument.Parse(File.ReadAllText(path));
            foreach (var key in new[]{"port","port_param"})
                if (config.RootElement.TryGetProperty(key,out var entry) && int.TryParse(entry.ToString(),out var port) && port>0 && port!=Engine.Port)
                    throw new InvalidOperationException($"Порт пресета {port} отличается от порта профиля {Engine.Port}. Выберите другой пресет или измените порт в разделе «Движки».");
            return ["--config", path, .. endpoint];
        }
        throw new InvalidOperationException("Выберите файл .kcpps или откройте окно настройки KoboldCpp.");
    }

    // Start KoboldCpp by checking port availability and launching the process if not already running.
    private async Task StartKoboldAsync(CancellationToken cancellationToken)
    {
        var arguments = KoboldArguments();
        var listener = await ProcessTreeController.FindListenerPidAsync(Engine.Port, cancellationToken);
        if (listener is not null)
        {
            if (ProcessTreeController.IsExpectedExecutable(listener.Value, Engine.Location))
                return;
            throw new InvalidOperationException($"[PORT_IN_USE] Порт {Engine.Port} занят другим приложением; запуск отменён.");
        }

        LaunchEngine(KoboldLaunch.Console || Preferred==null && KoboldLaunch.Preset == ModuleViewModel.Manual,
            Engine.Location,
            arguments,
            Path.GetDirectoryName(Engine.Location)!, "koboldcpp.log");
    }

    // Start ComfyUI by checking port availability and launching the process if not already running.
    private async Task StartComfyAsync(CancellationToken cancellationToken)
    {
        PathDiagnostics.Require(PathDiagnostics.Comfy());
        var port = int.Parse(HostConfiguration.ComfyPort, CultureInfo.InvariantCulture);
        var listener = await ProcessTreeController.FindListenerPidAsync(port, cancellationToken);
        if (listener is not null)
        {
            if (ProcessTreeController.IsExpectedExecutable(listener.Value, HostConfiguration.ComfyPython))
                return;
            throw new InvalidOperationException($"[PORT_IN_USE] Порт {port} занят другим приложением; запуск отменён.");
        }

        if (ProcessTreeController.IsExecutableRunning(HostConfiguration.ComfyPython))
            throw new InvalidOperationException("Python ComfyUI уже работает без подтверждённого порта. Проверьте процесс перед повторным запуском.");
        LaunchEngine(ComfyLaunch.Console,HostConfiguration.ComfyPython,ComfyArguments(),
            HostConfiguration.ComfyRoot,"comfyui.log");
    }

    public bool GpuVae { get; set; }
    // Generate ComfyUI launch arguments based on memory and VAE settings.
    internal string[] ComfyArguments()
    {
        string[] memory = ComfyLaunch.Preset switch
        {
            1 => ["--disable-dynamic-vram", "--lowvram"],
            2 => ["--novram"],
            _ => []
        };
        string[] vae=GpuVae ? [] : ["--cpu-vae"];
        return ["-u","main.py","--listen","127.0.0.1","--port",HostConfiguration.ComfyPort,
            "--disable-auto-launch","--offline","--disable-all-custom-nodes",..vae,..memory];
    }

    // Launch a process with specified arguments and log output to the provided log file.
    private void LaunchEngine(bool console, string executable, IEnumerable<string> arguments, string workingDirectory, string logName)
    {
        if (console)
        {
            var visible = new ProcessStartInfo(executable) { WorkingDirectory = workingDirectory, UseShellExecute = false, CreateNoWindow = false };
            foreach (var argument in arguments) visible.ArgumentList.Add(argument);
            using var started = Process.Start(visible) ?? throw new InvalidOperationException("Не удалось открыть консоль.");
            return;
        }
        var startInfo = new ProcessStartInfo
        {
            FileName = executable,
            WorkingDirectory = workingDirectory,
            UseShellExecute = false,
            CreateNoWindow = true,
            WindowStyle = ProcessWindowStyle.Hidden,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        foreach (var argument in arguments)
            startInfo.ArgumentList.Add(argument);

        var process = new Process { StartInfo = startInfo };
        process.OutputDataReceived += (_, args) => AppendLog(logName, args.Data);
        process.ErrorDataReceived += (_, args) => AppendLog(logName, args.Data);
        try
        {
            if (!process.Start())
                throw new InvalidOperationException($"Не удалось запустить {Path.GetFileName(executable)}.");
            process.BeginOutputReadLine();
            process.BeginErrorReadLine();
            // The window can close before the engine. Keep the pipe readers alive
            // until the engine and both asynchronous output streams have finished.
            var reader = new Thread(() =>
            {
                using (process)
                {
                    try
                    {
                        process.WaitForExit();
                        if (process.ExitCode != 0)
                            EngineOutput?.Invoke(Path.GetFileNameWithoutExtension(logName),
                                $"[PROCESS_EXIT] Процесс завершён с кодом {process.ExitCode}");
                    }
                    catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception)
                    {
                        AppendLog(logName, "[PROCESS_WAIT] " + ex.Message);
                    }
                }
            }) { IsBackground = false, Name = "Ruun output " + logName };
            reader.Start();
        }
        catch
        {
            process.Dispose();
            throw;
        }
    }

    public event Action<string, string>? EngineOutput;

    // Append a log line to the output handler and notify subscribers of the log content.
    private void AppendLog(string path, string? line)
    {
        if (string.IsNullOrWhiteSpace(line))
            return;
        var diagnosis = Diagnostics.Match(line);
        EngineOutput?.Invoke(Path.GetFileNameWithoutExtension(path), diagnosis == null ? line : $"{diagnosis} · {line}");

    }

    // Read Docker service statuses from the compose output and return them as a dictionary.
    private async Task<(Dictionary<string, DockerState> Services, string? Error)> ReadDockerServicesAsync(CancellationToken cancellationToken)
    {
        var result = await RunComposeAsync(["ps", "--all", "--format", "json"], cancellationToken, TimeSpan.FromSeconds(12));
        if (!result.Succeeded)
            return (new Dictionary<string, DockerState>(StringComparer.OrdinalIgnoreCase), Diagnostics.Docker(result.CombinedOutput));

        var services = new Dictionary<string, DockerState>(StringComparer.OrdinalIgnoreCase);
        foreach (var item in ParseJsonRecords(result.StandardOutput))
        {
            var service = GetString(item, "Service");
            if (string.IsNullOrWhiteSpace(service))
                continue;
            services[service] = new DockerState(
                GetString(item, "State") ?? "unknown",
                GetString(item, "Health") ?? "",
                GetString(item, "Status") ?? "");
        }
        return (services, null);
    }

    internal static readonly string N8nDirectory = Path.Combine(PanelPaths.Integrations,@"n8n");

    // Run a Docker Compose command for n8n with the specified arguments and return the result.
    private async Task<CommandResult> N8nComposeAsync(string[] args, CancellationToken token)
    {
        if (PathDiagnostics.Check("n8n", Path.Combine(N8nDirectory, "compose.yaml")) is string issue)
            return new CommandResult(-1, "", issue);
        var docker = ResolveDockerExecutable(out var error);
        if (error != null) return new CommandResult(-1, "", error);
        return await ProcessRunner.RunAsync(docker, new List<string> { "compose", "-f", Path.Combine(N8nDirectory, "compose.yaml") }.Concat(args).ToArray(),
            N8nDirectory, TimeSpan.FromSeconds(35), token);
    }

    // Control n8n by running a Docker Compose command and returning the service URL.
    private async Task<string> ControlN8nAsync(string operation, CancellationToken token)
    {
        var result = await N8nComposeAsync([operation, "n8n"], token);
        EnsureCommandSucceeded(result, "n8n");
        return $"n8n · {operation} · http://localhost:5678";
    }

    // Read n8n container status and return health details with fallback URL if not running.
    private async Task<ModuleStatus> ReadN8nAsync(CancellationToken token)
    {
        ModuleStatus Status(ModuleHealth health, string message, bool running, string? detail = null) =>
            new("n8n", "Автоматизация", "n8n · отдельный запуск", health, message, detail ?? "http://localhost:5678 · вне общего запуска и остановки", running);
        var result = await N8nComposeAsync(["ps", "--status", "running", "-q", "n8n"], token);
        if (!result.Succeeded) return Status(ModuleHealth.Unknown, "Compose недоступен", false, Diagnostics.Docker(result.CombinedOutput));
        if (string.IsNullOrWhiteSpace(result.StandardOutput)) return Status(ModuleHealth.Offline, "Остановлен", false);
        try
        {
            using var response = await Http.GetAsync("http://127.0.0.1:5678/healthz/readiness", token);
            response.EnsureSuccessStatusCode();
            return Status(ModuleHealth.Online, "Готов", true);
        }
        catch (Exception ex) when (!token.IsCancellationRequested)
        {
            return Status(ModuleHealth.Warning, "Запускается или не отвечает", true, $"/healthz/readiness · {Diagnostics.Explain(ex)}");
        }
    }

    // Check OmniRoute Docker status and return health based on Docker availability and API response.
    private async Task<ModuleStatus> ReadOmniRouteAsync(CancellationToken cancellationToken)
    {
        var compose = await RunOmniRouteComposeAsync(["ps", "--all", "--format", "json"], cancellationToken, TimeSpan.FromSeconds(10));
        if (!compose.Succeeded)
            return new ModuleStatus("omniroute", "Внешние модели", "OmniRoute · выбор провайдера вручную", ModuleHealth.Unknown, "Docker недоступен", Diagnostics.Docker(compose.CombinedOutput), false);

        var services = ParseJsonRecords(compose.StandardOutput).ToArray();
        var appState = services.FirstOrDefault(x => string.Equals(GetString(x, "Service"), "omniroute", StringComparison.OrdinalIgnoreCase));
        var state = appState.ValueKind == JsonValueKind.Object ? GetString(appState, "State") : null;
        var health = appState.ValueKind == JsonValueKind.Object ? GetString(appState, "Health") : null;
        if (!string.Equals(state, "running", StringComparison.OrdinalIgnoreCase))
        {
            var status = appState.ValueKind == JsonValueKind.Object ? GetString(appState, "Status") : "Контейнер не создан";
            return new ModuleStatus("omniroute", "Внешние модели", "OmniRoute · выбор провайдера вручную", ModuleHealth.Offline, "Остановлен", status ?? "Контейнер не создан", false);
        }

        try
        {
            using var response = await Http.GetAsync("http://127.0.0.1:20128/", cancellationToken);
            if (!response.IsSuccessStatusCode)
                return new ModuleStatus("omniroute", "Внешние модели", "OmniRoute · выбор провайдера вручную", ModuleHealth.Warning, "Шлюз работает, панель не отвечает", $"{Diagnostics.Http((int)response.StatusCode)} · Docker {health ?? "running"}", true);
        }
        catch (Exception ex)
        {
            return new ModuleStatus("omniroute", "Внешние модели", "OmniRoute · выбор провайдера вручную", ModuleHealth.Warning, "Шлюз работает, HTTP-проверка не прошла", Diagnostics.Explain(ex), true);
        }

        return new ModuleStatus("omniroute", "Внешние модели", "OmniRoute · выбор провайдера вручную", ModuleHealth.Online, "Шлюз доступен", "Локальная панель HTTP 200 · API закрыт API-ключом · провайдеры настраиваются отдельно", true);
    }

    // Extract model ID from JSON data array or return null if no valid model is found.
    internal static string? ReadModel(JsonElement root)
    {
        if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("data", out var data) || data.ValueKind != JsonValueKind.Array)
            throw new JsonException();
        if (data.GetArrayLength() == 0) return null;
        if (data[0].ValueKind != JsonValueKind.Object || !data[0].TryGetProperty("id", out var id) || id.ValueKind != JsonValueKind.String)
            throw new JsonException();
        return string.IsNullOrWhiteSpace(id.GetString()) ? null : id.GetString();
    }

    // Count items in a JSON array under a specified key or throw if structure is invalid.
    internal static int QueueCount(JsonElement root, string key)
    {
        if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty(key, out var items) || items.ValueKind != JsonValueKind.Array)
            throw new JsonException();
        return items.GetArrayLength();
    }

    // Check ComfyUI listener port and return status based on process and API health.
    private async Task<ComfyStatus> ReadComfyAsync(CancellationToken cancellationToken)
    {
        var listener = await SafeFindListenerPidAsync(8188, cancellationToken);
        if (listener is int pid && !ProcessTreeController.IsExpectedExecutable(pid, HostConfiguration.ComfyPython))
            return new ComfyStatus(new ModuleStatus("comfyui", "Генерация изображений и видео", "ComfyUI", ModuleHealth.Warning, "Порт занят", $"[PORT_IN_USE] Порт 8188 · PID {pid}. Владелец не подтверждён как ComfyUI.", false), -1, null);
        var endpoint = "/system_stats";
        try
        {
            using var statsResponse = await Http.GetAsync("http://127.0.0.1:8188/system_stats", cancellationToken);
            statsResponse.EnsureSuccessStatusCode();
            using var stats = JsonDocument.Parse(await statsResponse.Content.ReadAsStringAsync(cancellationToken));
            if (stats.RootElement.ValueKind != JsonValueKind.Object || !stats.RootElement.TryGetProperty("devices", out var list) || list.ValueKind != JsonValueKind.Array) throw new JsonException();
            var device = stats.RootElement.TryGetProperty("devices", out var devices) && devices.ValueKind == JsonValueKind.Array && devices.GetArrayLength() > 0
                ? devices[0]
                : default;
            ulong? vramFree = GetUInt64(device, "vram_free");
            ulong? vramTotal = GetUInt64(device, "vram_total");

            endpoint = "/queue";
            using var queueResponse = await Http.GetAsync("http://127.0.0.1:8188/queue", cancellationToken);
            queueResponse.EnsureSuccessStatusCode();
            using var queue = JsonDocument.Parse(await queueResponse.Content.ReadAsStringAsync(cancellationToken));
            var running = QueueCount(queue.RootElement, "queue_running");
            var pending = QueueCount(queue.RootElement, "queue_pending");
            var busy = running + pending > 0;
            var deviceName = GetString(device, "name") ?? "GPU";
            var memory = vramFree is { } free && vramTotal is { } total ? $"Свободно VRAM {FormatGiB(free)} / {FormatGiB(total)} GiB" : "VRAM: нет данных";
            var queueText = $"Очередь: {running} выполняется, {pending} ожидает";
            var vaeMode="неизвестно";
            if(stats.RootElement.TryGetProperty("system",out var system) && system.ValueKind==JsonValueKind.Object &&
                system.TryGetProperty("argv",out var argv) && argv.ValueKind==JsonValueKind.Array)
                vaeMode=argv.EnumerateArray().Any(a=>a.ToString() is "--cpu-vae" or "--cpu") ? "CPU" : "авто";
            var detail = $"HTTP 200 · {deviceName} · VAE {vaeMode} · {memory} · {queueText}";
            return new ComfyStatus(
                new ModuleStatus("comfyui", "Генерация изображений и видео", "ComfyUI · локальные workflow", busy ? ModuleHealth.Busy : ModuleHealth.Online, busy ? "Есть задания" : "Готова", detail, true, CanReleaseMemory: !busy),
                running + pending,
                vramFree,DeviceCuda(device)) {QueueIds=QueueIdentity(queue.RootElement)};
        }
        catch (Exception ex) when (!cancellationToken.IsCancellationRequested)
        {
            return ComfyUnavailable(listener, $"8188 {endpoint} · {Diagnostics.Explain(ex)}");
        }
    }

    // Return ComfyUI status as warning or offline depending on whether it is running but unresponsive.
    private static ComfyStatus ComfyUnavailable(int? listener, string issue)
    {
        var active = listener is not null || ProcessTreeController.IsExecutableRunning(HostConfiguration.ComfyPython);
        var health = active ? ModuleHealth.Warning : ModuleHealth.Offline;
        var state = active ? "Запущена, API не отвечает" : "Остановлена";
        var detail = active ? issue : "Модуль использует локальные модели ComfyUI.";
        return new ComfyStatus(new ModuleStatus("comfyui", "Генерация изображений и видео", "ComfyUI · локальные workflow", health, state, detail, active), -1, null);
    }

    // Build Docker module status based on Docker service health and container state.
    private async Task<ModuleStatus> BuildDockerModuleAsync(DockerModule definition, (Dictionary<string, DockerState> Services, string? Error) docker, CancellationToken cancellationToken)
    {
        if (docker.Error is not null)
            return new ModuleStatus(definition.Id, definition.Title, definition.Subtitle, ModuleHealth.Unknown, "Docker недоступен", docker.Error, false);
        if (!docker.Services.TryGetValue(definition.Service, out var state))
            return new ModuleStatus(definition.Id, definition.Title, definition.Subtitle, ModuleHealth.Offline, "Контейнер не создан", "[CONTAINER_MISSING] Контейнер не найден в проекте Compose.", false);
        if (state.State=="restarting")
            return new ModuleStatus(definition.Id,definition.Title,definition.Subtitle,ModuleHealth.Warning,
                "Перезапуск Docker","Сервис не готов. Проверьте журнал или остановите группу.",true,Restarting:true);
        if (!state.State.Equals("running", StringComparison.OrdinalIgnoreCase))
            return new ModuleStatus(definition.Id, definition.Title, definition.Subtitle, ModuleHealth.Offline, "Остановлен", string.IsNullOrWhiteSpace(state.Status) ? state.State : state.Status, false);

        if (state.Health.Equals("unhealthy", StringComparison.OrdinalIgnoreCase))
            return new ModuleStatus(definition.Id, definition.Title, definition.Subtitle, ModuleHealth.Warning, "Сбой проверки Docker", "[CONTAINER_UNHEALTHY] Проверьте журнал контейнера и его зависимости.", true);
        var serviceHealth = state.Health.Equals("healthy", StringComparison.OrdinalIgnoreCase)
            ? "Контейнер healthy"
            : state.Health.Length > 0 ? $"Container health: {state.Health}" : "Контейнер работает";
        if (definition.Id == "rag-api")
            serviceHealth += " · подключение провайдера эмбеддингов не проверялось";

        if (definition.HealthUrl is not null)
        {
            try
            {
                using var response = await Http.GetAsync(definition.HealthUrl, cancellationToken);
                if (!response.IsSuccessStatusCode)
                    return new ModuleStatus(definition.Id, definition.Title, definition.Subtitle, ModuleHealth.Warning, "Контейнер работает, API не готов", $"{Diagnostics.Http((int)response.StatusCode)} · {serviceHealth}", true);
            }
            catch (Exception ex) when (!cancellationToken.IsCancellationRequested)
            {
                return new ModuleStatus(definition.Id, definition.Title, definition.Subtitle, ModuleHealth.Warning, "Контейнер работает, HTTP-проверка не прошла", Diagnostics.Explain(ex), true);
            }
        }

        var containerOnly = definition.Id == "rag-api";
        return new ModuleStatus(definition.Id, definition.Title, definition.Subtitle,
            containerOnly ? ModuleHealth.Warning : ModuleHealth.Online,
            containerOnly ? "Контейнер запущен · индексация не проверена" : "Работает",
            string.IsNullOrWhiteSpace(state.Status) ? serviceHealth : $"{serviceHealth} · {state.Status}", true) { ContainerOnly=containerOnly };
    }

    // Run Docker Compose command with specified file and return result or error if paths are invalid.
    private async Task<CommandResult> RunComposeAsync(IReadOnlyList<string> operation, CancellationToken cancellationToken, TimeSpan? timeout = null)
    {
        if ((PathDiagnostics.Check("LibreChat", HostConfiguration.ComposeFile) ?? PathDiagnostics.Check("LibreChat", HostConfiguration.ComposeOverride)) is string issue)
            return new CommandResult(-1, "", issue);
        var docker = ResolveDockerExecutable(out var dockerError);
        if (dockerError is not null)
            return new CommandResult(-1, "", dockerError);
        var arguments = new List<string>
        {
            "compose", "-f", HostConfiguration.ComposeFile,
            "-f", HostConfiguration.ComposeOverride,
        };
        arguments.AddRange(operation);
        return await ProcessRunner.RunAsync(docker, arguments, HostConfiguration.LibreChat, timeout ?? TimeSpan.FromSeconds(35), cancellationToken);
    }

    // Run OmniRoute Docker Compose command with specified file and return result or error if path is invalid.
    private async Task<CommandResult> RunOmniRouteComposeAsync(IReadOnlyList<string> operation, CancellationToken cancellationToken, TimeSpan? timeout = null)
    {
        if (PathDiagnostics.Check("OmniRoute", HostConfiguration.OmniRouteComposeFile) is string issue)
            return new CommandResult(-1, "", issue);
        var docker = ResolveDockerExecutable(out var dockerError);
        if (dockerError is not null)
            return new CommandResult(-1, "", dockerError);
        var arguments = new List<string> { "compose", "-f", HostConfiguration.OmniRouteComposeFile };
        arguments.AddRange(operation);
        return await ProcessRunner.RunAsync(docker, arguments, HostConfiguration.OmniRouteDirectory, timeout ?? TimeSpan.FromSeconds(35), cancellationToken);
    }

    // Resolve Docker executable path using host configuration or default to "docker.exe".
    private static string ResolveDockerExecutable(out string? error)
    {
        error = PathDiagnostics.Docker();
        return string.IsNullOrWhiteSpace(HostConfiguration.DockerExecutable) ? "docker.exe" : HostConfiguration.DockerExecutable;
    }

    // Send interrupt signal to ComfyUI server and throw if the request fails.
    private static async Task InterruptComfyAsync(CancellationToken cancellationToken)
    {
        using var response = await Http.PostAsync("http://127.0.0.1:8188/interrupt", content: null, cancellationToken);
        if (!response.IsSuccessStatusCode)
            throw new InvalidOperationException($"ComfyUI /interrupt · {Diagnostics.Http((int)response.StatusCode)}");
    }

    // Wait for a specified port to close or throw timeout if it remains open after attempts.
    private async Task WaitForPortClosedAsync(int port, CancellationToken cancellationToken)
    {
        for (var attempt = 0; attempt < 30; attempt++)
        {
            if (await ProcessTreeController.FindListenerPidAsync(port, cancellationToken) is null)
                return;
            await Task.Delay(300, cancellationToken);
        }
        throw new TimeoutException($"[PORT_TIMEOUT] Порт {port} не освободился после остановки.");
    }

    // Resolve the dashboard module for the container runtime.
    private static DockerModule GetDockerModule(string id) => HostConfiguration.DockerModules.FirstOrDefault(x => x.Id == id)
        ?? throw new ArgumentOutOfRangeException(nameof(id), "Неизвестный модуль.");

    // Throw exception if Docker command fails with details from the result.
    private static void EnsureCommandSucceeded(CommandResult result, string title)
    {
        if (!result.Succeeded)
            throw new InvalidOperationException($"{Diagnostics.Docker(result.CombinedOutput)} · {title} ({result.ExitCode})");
    }

    // Return listener PID for a port or null if the operation fails.
    private static async Task<int?> SafeFindListenerPidAsync(int port, CancellationToken cancellationToken)
    {
        try { return await ProcessTreeController.FindListenerPidAsync(port, cancellationToken); }
        catch { return null; }
    }

    // Parse JSON output into elements, handling arrays or single objects as needed.
    private static IEnumerable<JsonElement> ParseJsonRecords(string output, bool strict = false)
    {
        if (string.IsNullOrWhiteSpace(output))
            yield break;
        var text = output.Trim();
        if (text.StartsWith("[", StringComparison.Ordinal))
        {
            using var document = JsonDocument.Parse(text);
            if (document.RootElement.ValueKind == JsonValueKind.Array)
            {
                // Accept both a JSON array and the line-oriented output of Compose.
                foreach (var item in document.RootElement.EnumerateArray())
                    yield return item.Clone();
            }
            yield break;
        }
        foreach (var line in text.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries))
        {
            JsonElement? record = null;
            try
            {
                using var document = JsonDocument.Parse(line);
                if (document.RootElement.ValueKind == JsonValueKind.Object)
                    record = document.RootElement.Clone();
            }
            catch (JsonException) when (!strict) { }
            if (strict && record is null) throw new JsonException("Не удалось прочитать состояние контейнера.");
            if (record is { } item)
                yield return item;
        }
    }

    // Extract string value from JSON object by property name or return null if not found.
    private static string? GetString(JsonElement element, string propertyName)
    {
        if (element.ValueKind != JsonValueKind.Object)
            return null;
        foreach (var property in element.EnumerateObject())
        {
            if (property.Name.Equals(propertyName, StringComparison.OrdinalIgnoreCase))
                return property.Value.ValueKind == JsonValueKind.String ? property.Value.GetString() : property.Value.ToString();
        }
        return null;
    }

    // Extract unsigned 64-bit integer value from JSON object by property name or return null.
    private static ulong? GetUInt64(JsonElement element, string propertyName)
    {
        if (element.ValueKind != JsonValueKind.Object)
            return null;
        foreach (var property in element.EnumerateObject())
        {
            if (property.Name.Equals(propertyName, StringComparison.OrdinalIgnoreCase))
                return property.Value.TryGetUInt64(out var value) ? value : null;
        }
        return null;
    }

    private static string FormatGiB(ulong bytes) => (bytes / (1024d * 1024d * 1024d)).ToString("0.0", CultureInfo.InvariantCulture);

    private sealed record DockerState(string State, string Health, string Status);
    private sealed record ComfyStatus(ModuleStatus Module, int ActiveQueueCount, ulong? FreeVram,bool? Cuda=null)
    {
        public string? QueueIds {get;init;}
    }

    // Compare IDs only. Queue entries also contain private prompts and workflow data.
    internal static string? QueueIdentity(JsonElement root)
    {
        var ids=new List<string>();
        // Check pending jobs as well as running ones before treating the queue as idle.
        foreach(var key in new[]{"queue_running","queue_pending"})
        foreach(var item in root.GetProperty(key).EnumerateArray())
        {
            if(item.ValueKind!=JsonValueKind.Array || item.GetArrayLength()<2 || item[1].ValueKind!=JsonValueKind.String ||
                string.IsNullOrWhiteSpace(item[1].GetString())) return null;
            ids.Add(key+":"+item[1].GetString());
        }
        return JsonSerializer.Serialize(ids);
    }
}
