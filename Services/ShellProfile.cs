// Describe chat frontends, their launch settings and shared dependencies. Validate the catalog before
// making a profile available for runtime control.

using System.Text.RegularExpressions;

namespace AIControlPanel.Services;

internal sealed record ShellProfile(string Id, string Name, string Kind, string FilePath,
    string Data, int Port, string[] Dependencies, string[] Services)
{
    // Retain the serialized key used by 0.6.1 profiles. Never send it as a module command.
    public const string ActiveEngine = "koboldcpp";
    public static readonly Dictionary<string,string> Shared = new()
    {
        [ActiveEngine]="Активный LLM-движок", ["comfyui"]="ComfyUI", ["stt-local"]="Faster-Whisper",
        ["omniroute"]="OmniRoute", ["n8n"]="n8n"
    };
    // Provide default shell profile configurations for known AI applications.
    public static ShellProfile[] Defaults() => [
        new("libre","LibreChat","LibreChat","","",3080,[],ShellGroup.LibreChat.Services),
        new("anything","AnythingLLM","Desktop",Path.Combine(PanelPaths.Ai,@"AnythingLLM\AnythingLLM.exe"),"",0,[],[]),
        new("openweb","Open WebUI","Open WebUI",Path.Combine(PanelPaths.Ai,@"Interfaces\OpenWebUI\Runtime\python\Scripts\open-webui.exe"),
            Path.Combine(PanelPaths.Ai,@"Data\OpenWebUI"),8080,[],[])
    ];
    public bool Libre => Id == "libre";
    public bool Compose => Kind == "Compose";
    public string Location => Libre ? HostConfiguration.ComposeFile : FilePath;
    public ShellGroup Group => Libre ? ShellGroup.LibreChat : new("profile", Name, Services);
    // Check for missing files or directories that could prevent a profile from functioning.
    public string? Problem()
    {
        if (!File.Exists(Location)) return $"Файл не найден · {Location}";
        if (Libre && !File.Exists(HostConfiguration.ComposeOverride)) return "Не найден docker-compose.override.yml";
        if (Kind == "Open WebUI" && !Directory.Exists(Data)) return $"Нет каталога данных · {Data}";
        return null;
    }

    // Validate the profile's name, dependencies, and service names for correctness and uniqueness.
    public void Validate()
    {
        if (string.IsNullOrWhiteSpace(Name) || Name.Length > 40 || string.IsNullOrWhiteSpace(Id) ||
            Dependencies.Any(d => !Shared.ContainsKey(d)) || Dependencies.Distinct().Count() != Dependencies.Length)
            throw new InvalidOperationException("Проверьте название (до 40 символов) и зависимости.");
        if (Services==null || FilePath==null || Data==null) throw new InvalidDataException("Профиль оболочки неполный.");
        if (Libre && Kind == "LibreChat") return;
        if (Libre || Kind is not ("Desktop" or "Open WebUI" or "Compose") ||
            !Path.IsPathFullyQualified(FilePath) || !Path.IsPathRooted(FilePath) || FilePath.StartsWith(@"\\") ||
            !(Compose ? Regex.IsMatch(FilePath, @"\.ya?ml$", RegexOptions.IgnoreCase) : FilePath.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)))
            throw new InvalidOperationException("Выберите локальный EXE или файл Compose соответствующего типа.");
        if (Kind == "Open WebUI" && (!Path.IsPathFullyQualified(Data) || Port is < 1 or > 65535))
            throw new InvalidOperationException("Укажите полный путь к данным Open WebUI и порт от 1 до 65535.");
        if (Compose && (Services.Length == 0 || Services.Any(s => !Regex.IsMatch(s, @"^[A-Za-z0-9_][A-Za-z0-9_.-]*$")) ||
            Services.Distinct().Count() != Services.Length))
            throw new InvalidOperationException("Укажите уникальные имена сервисов Compose через запятую.");
    }
}

internal sealed record ShellCatalog(string ActiveId, ShellProfile[] Profiles)
{
    public ShellProfile Active => Profiles.Single(p => p.Id == ActiveId);
    public static ShellCatalog Defaults() => new("libre", ShellProfile.Defaults());
    // Validate that all profiles are unique and that each profile's data is consistent and valid.
    internal void Validate()
    {
        if (Profiles.Count(p => p.Libre) != 1 || Profiles.Select(p => p.Id).Distinct().Count() != Profiles.Length ||
            Profiles.Select(p => p.Name).Distinct(StringComparer.OrdinalIgnoreCase).Count() != Profiles.Length)
            throw new InvalidOperationException("Названия профилей должны быть уникальными.");
        foreach (var p in Profiles) p.Validate();
        _ = Active;
    }
    public static ShellCatalog Load(string path) => LoadChecked(path,out _);
    // Load the saved profiles while preserving validation diagnostics.
    internal static ShellCatalog LoadChecked(string path,out string? warning) =>
        ConfigurationFile.Load<ShellCatalog>(path,Defaults,c=>c.Validate(),out warning);
    public void Save(string path) => ConfigurationFile.Save(path,this,c=>c.Validate());
}
