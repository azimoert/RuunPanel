// Check diagnostic results and their presentation. Use controlled conditions to exercise reporting without
// repairing the host.

using System.Net;
using System.Net.NetworkInformation;
using System.Text;
using System.Text.Json;
using AIControlPanel.Models;

namespace AIControlPanel.Services;

internal enum Finding { Attention, Unknown, Stopped, Ready }
internal sealed record CheckRow(string Area,string Label,Finding Level,string Message,string Advice,string Local="")
{
    public string Status=>Level switch {
        Finding.Ready=>"Готово",Finding.Attention=>"Проверить",Finding.Stopped=>"Остановлено",_=>"Нет данных"};
    public string Heading=>Area+"  ·  "+Label;
    public string Explanation=>string.Join("\n",new[]{Message,Advice,Local}.Where(x=>x.Length>0));
}

internal sealed record Inspection(DateTimeOffset Created,CheckRow[] Rows)
{
    // Only fixed descriptions and labels from the panel may enter the report.
    // Local details, exception text, paths, prompts and server replies stay out.
    public string Markdown()
    {
        var b=new StringBuilder($"# Ruun Panel {typeof(Inspection).Assembly.GetName().Version} · диагностика\n\n{Created:dd.MM.yyyy HH:mm:ss zzz}\n\n");
        foreach(var area in Rows.GroupBy(x=>x.Area))
        {
            b.AppendLine("## "+area.Key).AppendLine();
            foreach(var row in area)
                b.AppendLine($"- **{row.Status} · {row.Label}** — {row.Message} {row.Advice}".TrimEnd());
            b.AppendLine();
        }
        return b.ToString();
    }

    // Check Docker service status and report findings with health and advice.
    internal static CheckRow Service(string label,ModuleStatus? status,string area="Службы")
    {
        if(status?.State=="Docker недоступен")
            return new(area,label,Finding.Unknown,"Нет состояния Docker Compose.","Проверьте раздел Docker в этом отчёте.");
        if(status?.State=="Сервер доступен" && status.Health==ModuleHealth.Warning)
            return new(area,label,Finding.Attention,"API доступен, модель не загружена.","Выберите и загрузите модель на вкладке «Модели».");
        if(status==null || status.Health==ModuleHealth.Unknown)
            return new(area,label,Finding.Unknown,"Нет подтверждённого состояния.","Проверьте пути и доступность службы в обзоре.");
        if(status.Id=="rag-api" && status.ContainerOnly && status.IsRunning && !status.Restarting)
            return new(area,label,Finding.Ready,"Контейнер RAG запущен.","Функциональную проверку см. в разделе «Функции».");
        if(status.State=="Контейнер не создан")
            return new(area,label,Finding.Attention,"Контейнер отсутствует.","Проверьте состав проекта Compose.");
        if(status.State=="Порт занят")
            return new(area,label,Finding.Attention,"Не подтверждён владелец порта.","Проверьте процесс и порт в профиле. Не останавливайте неизвестный процесс.");
        if(status.Health==ModuleHealth.Offline)
            return new(area,label,Finding.Stopped,"Служба не запущена.","Для проверки работающей службы запустите её из обзора.");
        if(status.Health==ModuleHealth.Warning)
            return new(area,label,Finding.Attention,status.Restarting?"Циклический перезапуск.":"Готовность не подтверждена.",
                status.Restarting?"Проверьте журналы контейнера и его зависимости.":"Откройте карточку службы в обзоре и проверьте зависимости.");
        return new(area,label,Finding.Ready,status.Health==ModuleHealth.Busy?"Служба доступна и занята.":"Проверка состояния пройдена.","");
    }

    // Validate port usage and report conflicts or missing listeners.
    internal static CheckRow Port(string label,int port,bool conflict,bool? listening,ModuleStatus? service)
    {
        var local="TCP "+port;
        if(conflict || service?.State=="Порт занят")
            return new("Порты",label,Finding.Attention,conflict?"Порт назначен нескольким компонентам.":"Не подтверждён владелец порта.",
                "Проверьте порты и пути в профилях.",local);
        if(listening==null) return new("Порты",label,Finding.Unknown,"Список слушателей недоступен.","Повторите проверку.",local);
        if(listening==true) return new("Порты",label,Finding.Ready,"Локальный TCP-порт прослушивается.","Принадлежность проверяйте по статусу API.",local);
        return new("Порты",label,service?.IsRunning==true?Finding.Attention:Finding.Stopped,
            "Локальный слушатель отсутствует.",service?.IsRunning==true?"Дождитесь загрузки и проверьте привязку порта.":"",local);
    }
}

internal sealed partial class StackManager
{
    // Determine if a device is CUDA-based using JSON properties.
    internal static bool? DeviceCuda(JsonElement device)
    {
        if(device.ValueKind!=JsonValueKind.Object) return null;
        if(device.TryGetProperty("type",out var type) && type.ValueKind==JsonValueKind.String &&
           !string.IsNullOrWhiteSpace(type.GetString())) return type.GetString()!.Equals("cuda",StringComparison.OrdinalIgnoreCase);
        return device.TryGetProperty("name",out var name) && name.ValueKind==JsonValueKind.String &&
            name.GetString()!.StartsWith("cuda:",StringComparison.OrdinalIgnoreCase) ? true : null;
    }

    // Inspect system configuration and collect check results with cancellation support.
    internal async Task<Inspection> InspectAsync(string dir,CancellationToken token)
    {
        var rows=new List<CheckRow>();
        void Test(string area,string label,bool ok,string yes,string no,string advice,string local="")=>
            rows.Add(new(area,label,ok?Finding.Ready:Finding.Attention,ok?yes:no,ok?"":advice,local));
        void Unknown(string area,string label,string advice)=>rows.Add(new(area,label,Finding.Unknown,"Проверка недоступна.",advice));
        string FileAt(string file)=>Path.Combine(dir,file);
        // Load and validate configuration data with error reporting and advice.
        T? Read<T>(string label,Func<(T data,string? warning)> load) where T:class
        {
            try
            {
                var (value,warning)=load();
                Test("Настройки",label,warning==null,"Профили прочитаны или используются стандартные.","Использована резервная копия.",
                    "Проверьте основной файл и сохраните исправленные настройки.");
                return value;
            }
            catch(Exception){Test("Настройки",label,false,"","Не удалось прочитать профили.","Проверьте формат JSON и копию .bak.");return null;}
        }

        var settings=new AppSettingsStore().Load();
        Test("Настройки","Пути",settings.Warning==null,"Настройки путей прочитаны или используются стандартные.",
            "Панель использует резервные или стандартные пути после ошибки чтения.","Проверьте settings.json в разделе настроек.");
        var shells=Read("Оболочки",()=> (ShellCatalog.LoadChecked(FileAt("shells.json"),out var w),w));
        var engines=Read("Движки",()=> (EngineCatalog.LoadChecked(FileAt("engines.json"),out var w),w));
        var library=Read("Модели",()=> (ModelLibrary.Load(FileAt("models.json"),out var w),w));
        var gen=Read("Генерация",()=> (GenerationCatalog.Load(FileAt("generation.json"),out var w),w));
        var tasks=Read("Задачи",()=> (TaskBook.Load(FileAt("tasks.json"),out var w),w));
        var addons=Read("Модули",()=> (AddonCatalog.Load(FileAt("modules.json"),out var w),w));
        if(shells!=null) Profile=shells.Active;
        if(engines!=null) Engine=engines.Active;
        Test("Программы","Оболочка",Profile.Problem()==null,"Файлы профиля найдены.","Не найдены обязательные файлы или каталог данных.",
            "Проверьте пути на вкладке «Оболочки».",Profile.Name+" · "+Profile.Location);
        Test("Программы","LLM-движок",File.Exists(Engine.Location),"Файл запуска найден.","Не найден файл запуска.",
            "Выберите исполняемый файл на вкладке «Движки».",Engine.Name+" · "+Engine.Location);
        Test("Программы","ComfyUI",PathDiagnostics.Comfy()==null,"Каталог, Python и main.py найдены.","Не хватает файлов ComfyUI.",
            "Проверьте каталог и Python в настройках.",HostConfiguration.ComfyRoot);
        Test("Программы","Docker CLI",PathDiagnostics.Docker()==null,"Клиент найден.","Клиент не найден.","Проверьте путь к docker.exe.");
        Test("Программы","Node.js для MCP",(Environment.GetEnvironmentVariable("PATH")??"").Split(Path.PathSeparator)
            .Any(x=>Path.IsPathFullyQualified(x.Trim('"')) && File.Exists(Path.Combine(x.Trim('"'),"node.exe"))),
            "node.exe найден в PATH.","node.exe не найден в PATH.","Проверьте явный путь к Node.js в клиенте MCP.");

        token.ThrowIfCancellationRequested();
        DashboardSnapshot? snapshot=null;
        // Continue with partial diagnostics if the dashboard probe fails.
        try {snapshot=await ReadDashboardAsync(token);}
        catch(Exception) when(!token.IsCancellationRequested){Unknown("Службы","Обзор","Проверьте настройки и повторите опрос.");}
        ModuleStatus? Status(string id)=>snapshot?.Modules.FirstOrDefault(x=>x.Id==id);
        var shellId=Profile.Libre?"librechat-api":"profile";
        rows.Add(Inspection.Service("LLM-движок",Status(Engine.ModuleId),"API"));
        rows.Add(Inspection.Service("ComfyUI · статистика и очередь",Status("comfyui"),"API"));
        rows.Add(Inspection.Service(Profile.Libre?"LibreChat · API":"Оболочка",Status(shellId)));
        rows.Add(Inspection.Service("n8n",Status("n8n")));
        rows.Add(Inspection.Service("OmniRoute",Status("omniroute")));
        // Probe Docker directly if the dashboard could not establish daemon status.
        bool daemon=snapshot?.RunningContainers!=null;
        if(!daemon)
        {
            try
            {
                var docker=ResolveDockerExecutable(out var issue);
                if(issue==null)
                {
                    var reply=await ProcessRunner.RunAsync(docker,["version","--format","{{.Server.Version}}"],
                        timeout:TimeSpan.FromSeconds(5),cancellationToken:token);
                    daemon=reply.Succeeded && !string.IsNullOrWhiteSpace(reply.StandardOutput);
                }
            }
            catch(Exception) when(!token.IsCancellationRequested){}
        }
        if(daemon) rows.Add(new("Docker","Docker Engine",Finding.Ready,"Сервер Docker отвечает.",""));
        else Unknown("Docker","Docker Engine","Проверьте Docker Desktop, контекст и доступ к службе Docker.");
        if(snapshot?.RunningContainers is int count)
            rows.Add(new("Docker","Compose LibreChat",Finding.Ready,"Состояние проекта прочитано.","","Работают служб · "+count));
        else if(daemon) rows.Add(new("Docker","Compose LibreChat",Finding.Attention,"Docker доступен, проект не прочитан.",
            "Проверьте каталог LibreChat, файлы Compose и плагин docker compose."));
        else Unknown("Docker","Compose LibreChat","Проверьте Docker Desktop, контекст Docker и файлы Compose.");
        foreach(var item in HostConfiguration.DockerModules.Where(x=>x.Id=="stt-local" || Profile.Libre && x.Id!=shellId))
            rows.Add(Inspection.Service(item.Title,Status(item.Id),"Docker"));

        var ports=new List<(string name,int port,string id)>{
            ("LLM-движок",Engine.Port,Engine.ModuleId),("ComfyUI",int.Parse(HostConfiguration.ComfyPort),"comfyui"),
            ("OmniRoute",HostConfiguration.OmniRoutePort,"omniroute"),("n8n",5678,"n8n")};
        if(Profile.Libre) ports.AddRange([("LibreChat",3080,shellId),("Администрирование",3000,"admin-panel")]);
        else if(Profile.Port>0) ports.Add(("Оболочка",Profile.Port,shellId));
        HashSet<int>? listeners=null;
        try {listeners=IPGlobalProperties.GetIPGlobalProperties().GetActiveTcpListeners()
            .Where(x=>IPAddress.IsLoopback(x.Address)||x.Address.Equals(IPAddress.Any)||x.Address.Equals(IPAddress.IPv6Any))
            .Select(x=>x.Port).ToHashSet();}
        catch(NetworkInformationException){}
        foreach(var p in ports) rows.Add(Inspection.Port(p.name,p.port,ports.Count(x=>x.port==p.port)>1,listeners?.Contains(p.port),Status(p.id)));

        if(Profile.Libre)
        {
            var rag=Status("rag-api");
            if(rag?.IsRunning==true)
                Unknown("Функции","RAG · индексация","Проверьте подключение провайдера эмбеддингов в LibreChat. Документы не отправлялись.");
            if(Status("meilisearch")?.IsRunning==true)
                Unknown("Функции","Поиск по чатам","Проверьте SEARCH в LibreChat. Переписки не читались.");
        }
        if(snapshot?.System.GpuName is not null)
            rows.Add(new("Ускорение","NVIDIA",Finding.Ready,"nvidia-smi видит видеокарту.",""));
        else Unknown("Ускорение","NVIDIA","Проверьте драйвер NVIDIA и доступность nvidia-smi.");
        if(snapshot?.ComfyCuda is bool cuda)
            Test("Ускорение","CUDA ComfyUI",cuda,"Первое устройство ComfyUI использует CUDA.","ComfyUI сообщает о другом типе устройства.",
                "Если нужен GPU, проверьте окружение PyTorch и параметры запуска.");
        else Unknown("Ускорение","CUDA ComfyUI","Проверьте устройства в /system_stats работающего ComfyUI.");

        foreach(var key in Profile.Dependencies.Concat(Engine.Dependencies).Distinct())
            rows.Add(Inspection.Service(ShellProfile.Shared[key],Status(key==ShellProfile.ActiveEngine?Engine.ModuleId:key),"Зависимости"));
        if(library?.Selected.GetValueOrDefault(Engine.Id) is {} choice)
        {
            bool valid=false;
            try
            {
                if(Engine.Kind==EngineProfile.Kobold){DirectArguments(Engine,choice);valid=true;}
                else valid=Engine.Kind==choice.Source;
            }
            catch(Exception){}
            Test("Функции","Выбранная модель",valid,Engine.Kind==EngineProfile.Kobold?"Заголовок GGUF и контекст проверены.":"Тип источника соответствует движку.",
                "Модель или параметры не подходят.","Перевыберите модель и контекст на вкладке «Модели».");
        }
        else Unknown("Функции","Выбранная модель","Явный выбор отсутствует. Проверьте пресет или раздел «Модели».");
        if(gen!=null) await InspectGraphAsync(gen.Active,rows,Status("comfyui"),token);
        if(tasks!=null && shells!=null && engines!=null && library!=null && gen!=null)
        {
            var state=new TaskState(shells,engines,library,gen);
            foreach(var (name,p) in tasks.Slots)
            {
                bool ok;
                try {state.Select(p);ok=p.Model is not {Source:"GGUF"} c || File.Exists(c.Key);}
                catch(Exception){ok=false;}
                Test("Связи задач",name,ok,"Связанные профили найдены.","Нарушена связь с профилем или GGUF.","Откройте «Задачи» и сохраните набор заново.");
            }
        }
        if(addons!=null)
        {
            var seen=new HashSet<string>();
            foreach(var role in Addon.Roles)
            foreach(var p in addons.Plan(addons.Active(role).Id))
            {
                token.ThrowIfCancellationRequested();
                if(!seen.Add(p.Id)) continue;
                if(p.BuiltIn && p.Managed)
                {
                    if(p.LibreOnly && !Profile.Libre) Unknown("Модули",p.Role,"Для проверки нужна активная оболочка LibreChat.");
                    continue;
                }
                if(p.Kind==Addon.Manual || p.Id is "tts" or "external")
                {Unknown("Модули",p.Role,"Проверьте вручную в клиенте. Запросы не отправлялись.");continue;}
                try
                {
                    var probe=await ProbeAddonAsync(p,token);
                    var file=p.Kind==Addon.FileCheck || p.Id is "mcp-comfy" or "bge";
                    Test("Модули",p.Role,probe.Ready,file?"Файл найден. Выполнение не проверялось.":"Локальная проверка прошла.",
                        "Проверка не пройдена.","Проверьте цель и зависимости в разделе «Модули».",p.Name);
                }
                catch(Exception) when(!token.IsCancellationRequested){Unknown("Модули",p.Role,"Проверьте локальный адрес, путь или контейнер.");}
            }
        }
        token.ThrowIfCancellationRequested();
        return new(DateTimeOffset.Now,rows.OrderBy(r=>r.Level).ToArray());
    }

    // Parse and validate generation workflow with error handling and reporting.
    private async Task InspectGraphAsync(GenerationProfile p,List<CheckRow> rows,ModuleStatus? server,CancellationToken token)
    {
        GenerationPlan plan;
        try {plan=GenerationPlan.Configure(p.Workflow,HostConfiguration.ComfyRoot,"","",p.Models,p.Parameters);}
        catch(Exception)
        {
            rows.Add(new("Функции","Workflow",Finding.Attention,"Не удалось подготовить граф.","Проверьте JSON, модели и параметры в «Генерации».",p.Name));
            return;
        }
        bool ok=plan.Errors.Length==plan.MissingReferenceCount;
        rows.Add(new("Функции","Workflow",ok?Finding.Ready:Finding.Attention,
            ok?"Проверены граф и файлы весов.":"Не хватает файлов или нарушены связи графа.",
            !ok?"Откройте проверку профиля генерации.":plan.Reference?"Для запуска потребуется исходное изображение.":"",p.Name));
        if(ok && server?.Health is ModuleHealth.Online or ModuleHealth.Busy)
        {
            try
            {
                var missing=await CheckGenerationAsync(plan,token);
                rows.Add(new("Функции","Узлы ComfyUI",missing.Length==0?Finding.Ready:Finding.Attention,
                    missing.Length==0?"Узлы и варианты доступны.":"Сервер не предлагает часть узлов или параметров.",
                    missing.Length==0?"":"Сверьте граф с каталогом сервера в «Генерации»."));
                return;
            }
            catch(Exception) when(!token.IsCancellationRequested){}
        }
        rows.Add(new("Функции","Узлы ComfyUI",Finding.Unknown,"Каталог сервера не проверен.","Проверьте граф и доступность /object_info."));
    }
}
