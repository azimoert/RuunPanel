// Define optional component roles and their selectable profiles. Validate saved targets and references
// before the panel uses them.

using System.Text.RegularExpressions;

namespace AIControlPanel.Services;

internal sealed record Addon(string Id,string Role,string Name,string Description,string Kind,string Target,string[] Dependencies)
{
    internal const string Native="Встроенный", FileCheck="Файл", LocalApi="Локальный HTTP", Container="Docker", Manual="Вручную";
    internal static readonly string[] Kinds=[LocalApi,FileCheck,Container,Manual];
    internal static readonly string[] Roles=["STT","TTS","Эмбеддинги","RAG","Векторная база","Поиск","MCP","Автоматизация","Маршрутизация","Внешний провайдер"];
    public bool BuiltIn=>Kind==Native;
    public string Caption=>Role+" · "+Name;
    public bool LibreOnly=>BuiltIn && ShellGroup.LibreChat.Contains(Id);
    public bool Managed=>Kind==Container || BuiltIn && Id is "stt-local" or "n8n" or "omniroute" or "rag-api" or "vectordb" or "meilisearch";
    // Define standard add-ons with roles, descriptions, and deployment details.
    public static Addon[] Standard()=>[
        new("stt-local",Roles[0],"Faster-Whisper","Распознавание речи. Отдельная служба проекта LibreChat.",Native,"Docker Compose · stt-local",[]),
        new("tts",Roles[1],"Синтез речи","Добавьте профиль TTS для локальной озвучки.",Native,"Сервис не задан",[]),
        new("bge",Roles[2],"BGE-M3","Проверяется наличие весов. Подключение к RAG настраивается отдельно.",Native,Path.Combine(PanelPaths.Ai,@"Models\Embeddings\bge-m3-q8_0.gguf"),[]),
        new("rag-api",Roles[3],"LibreChat RAG API","Обработка документов. Локальные эмбеддинги требуют отдельной настройки.",Native,"Docker Compose · rag_api",["vectordb"]),
        new("vectordb",Roles[4],"PostgreSQL + pgvector","Хранилище векторов LibreChat.",Native,"Docker Compose · vectordb",[]),
        new("meilisearch",Roles[5],"Meilisearch","Состояние контейнера поиска. Настройка SEARCH в LibreChat не меняется.",Native,"Docker Compose · meilisearch",[]),
        new("mcp-comfy",Roles[6],"ComfyUI MCP","Клиент запускает мост через stdio. Проверяется файл сервера. Для генерации нужен ComfyUI.",Native,Path.Combine(PanelPaths.Integrations,@"comfyui-mcp\server.cjs"),[]),
        new("n8n",Roles[7],"n8n","Сценарии автоматизации. Служба управляется отдельно от стека.",Native,"Docker Compose · localhost:5678",[]),
        new("omniroute",Roles[8],"OmniRoute","Шлюз провайдеров. Команды управления затрагивают также Redis.",Native,"Docker Compose · порт 20128",[]),
        new("external",Roles[9],"Выбор провайдера","Подключение в клиенте или шлюзе. Запросы к платным API не выполняются.",Native,"Ручная настройка без ключей",[])
    ];
}

internal sealed record AddonCatalog(Addon[] Custom,Dictionary<string,string> Preferred)
{
    public Addon[] All=>[..Addon.Standard(),..Custom];
    public static AddonCatalog Defaults()=>new([],new());
    public Addon Active(string role)=>All.First(p=>p.Id==Preferred.GetValueOrDefault(role,All.First(x=>x.Role==role).Id));
    public Addon Get(string id)=>All.FirstOrDefault(p=>p.Id==id) ?? throw new InvalidDataException("Неизвестный модуль · "+id);

    // Resolve dependencies for a given add-on, detecting cycles and missing items.
    public Addon[] Plan(string id)
    {
        var map=All.ToDictionary(p=>p.Id);
        var visiting=new HashSet<string>();
        var done=new HashSet<string>();
        var list=new List<Addon>();
        // Recursively process dependencies of an add-on, tracking visited and completed items.
        void Visit(string key)
        {
            if(done.Contains(key)) return;
            if(!map.TryGetValue(key,out var item)) throw new InvalidDataException("Не найдена зависимость · "+key);
            if(!visiting.Add(key)) throw new InvalidDataException("Цикл зависимостей · "+item.Name);
            foreach(var child in item.Dependencies) Visit(child);
            visiting.Remove(key);
            done.Add(key);
            list.Add(item);
        }
        Visit(id);
        return list.ToArray();
    }

    // Validate add-on catalog data, ensuring uniqueness, format, and role consistency.
    internal static void Validate(AddonCatalog data)
    {
        if(data.Custom==null || data.Preferred==null || data.Custom.Length>256)
            throw new InvalidDataException("Проверьте каталог модулей.");
        foreach(var p in data.Custom)
        {
            if(p==null || !Guid.TryParseExact(p.Id,"N",out _) || !Addon.Roles.Contains(p.Role) ||
                !Addon.Kinds.Contains(p.Kind) || string.IsNullOrWhiteSpace(p.Name) || string.IsNullOrWhiteSpace(p.Description) ||
                p.Dependencies==null || p.Dependencies.Any(string.IsNullOrWhiteSpace) ||
                p.Dependencies.Distinct().Count()!=p.Dependencies.Length || p.Target==null)
                throw new InvalidDataException("Укажите роль, уникальное имя, описание и тип подключения.");
            if(p.Kind==Addon.LocalApi && (!Uri.TryCreate(p.Target,UriKind.Absolute,out var url) ||
                url.Scheme!="http" || url.Host!="127.0.0.1" || url.Port<1 ||
                url.UserInfo!="" || url.Query!="" || url.Fragment!=""))
                throw new InvalidDataException("Укажите http://127.0.0.1:порт/health без логина, ключей и параметров.");
            if(p.Kind==Addon.FileCheck && !ModelLibrary.Local(p.Target))
                throw new InvalidDataException("Укажите полный локальный путь к файлу.");
            if(p.Kind==Addon.Container && !Regex.IsMatch(p.Target,@"\A[a-zA-Z0-9][a-zA-Z0-9_.-]{0,127}\z"))
                throw new InvalidDataException("Укажите точное имя существующего контейнера Docker.");
        }
        var all=data.All;
        if(all.Select(p=>p.Id).Distinct().Count()!=all.Length ||
           all.Select(p=>p.Name.Trim()).Distinct(StringComparer.OrdinalIgnoreCase).Count()!=all.Length ||
           data.Custom.Where(p=>p.Kind==Addon.Container).GroupBy(p=>p.Target).Any(g=>g.Count()>1))
            throw new InvalidDataException("Названия модулей и имена контейнеров должны быть уникальны.");
        foreach(var pair in data.Preferred)
            if(data.Get(pair.Value).Role!=pair.Key) throw new InvalidDataException("Выбран профиль другой роли.");
        foreach(var p in data.Custom) data.Plan(p.Id);
    }

    // Create a new catalog with the selected add-on as the preferred choice for its role.
    public AddonCatalog Choose(Addon item)
    {
        var custom=Custom.Where(p=>p.Id!=item.Id).ToList();
        if(!item.BuiltIn) custom.Add(item);
        var choices=new Dictionary<string,string>(Preferred);
        foreach(var role in Preferred.Where(k=>k.Value==item.Id).Select(k=>k.Key)) choices.Remove(role);
        choices[item.Role]=item.Id;
        return new(custom.ToArray(),choices);
    }
    // Remove a custom add-on, checking for built-in status and dependencies.
    public AddonCatalog Remove(string id)
    {
        if(Get(id).BuiltIn) throw new InvalidOperationException("Встроенный профиль нельзя удалить.");
        var consumers=All.Where(p=>p.Dependencies.Contains(id)).Select(p=>p.Name).ToArray();
        if(consumers.Length>0) throw new InvalidOperationException("Сначала снимите зависимость у "+string.Join(", ",consumers));
        return new(Custom.Where(p=>p.Id!=id).ToArray(),Preferred.Where(x=>x.Value!=id).ToDictionary());
    }
    public static AddonCatalog Load(string path,out string? warning)=>ConfigurationFile.Load<AddonCatalog>(path,Defaults,Validate,out warning);
    public void Save(string path)=>ConfigurationFile.Save(path,this,Validate);
}
