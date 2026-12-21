// Define supported inference engines and validate their launch settings. The catalog tracks the active
// profile separately from the available choices.


namespace AIControlPanel.Services;

internal sealed record EngineProfile(string Id, string Name, string Kind, string FilePath, int Port, string[] Dependencies)
{
    public const string Kobold = "KoboldCpp", Ollama = "Ollama", Studio = "LM Studio";
    public static readonly string[] Kinds = [Kobold,Ollama,Studio];
    public string Location => Id=="koboldcpp" && FilePath.Length==0 ? HostConfiguration.KoboldExecutable : FilePath;
    public string BaseUrl => $"http://127.0.0.1:{Port}";
    public string ModuleId => Kind==Kobold ? "koboldcpp" : "engine";
    public string ApiPath => Kind switch { Ollama=>"/api/ps", Studio=>"/api/v1/models", _=>"/v1/models" };
    public static int DefaultPort(string kind) => kind switch { Ollama=>11434, Studio=>1234, _=>5001 };
    // Return default executable path for AI engine based on type and environment.
    public static string DefaultPath(string kind)
    {
        if (kind==Kobold) return HostConfiguration.KoboldExecutable;
        var home=Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        var local=Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        string[] paths=kind==Ollama
            ? [Path.Combine(local,"Programs","Ollama","ollama.exe"), Path.Combine(PanelPaths.Ai,@"Engine\Ollama\ollama.exe")]
            : [Path.Combine(home,".lmstudio","bin","lms.exe"),Path.Combine(home,".cache","lm-studio","bin","lms.exe")];
        var exe=Path.GetFileName(paths[0]);
        return paths.Concat((Environment.GetEnvironmentVariable("PATH")??"").Split(';')
            .Where(d=>Path.IsPathFullyQualified(d) && !d.StartsWith(@"\\")).Select(d=>Path.Combine(d,exe)))
            .FirstOrDefault(File.Exists) ?? paths[0];
    }

    // Validate engine profile properties for uniqueness, format, and dependencies.
    public void Validate()
    {
        if (Id=="comfyui" || string.IsNullOrWhiteSpace(Id) || string.IsNullOrWhiteSpace(Name) || Name.Length>40 || !Kinds.Contains(Kind)
            || (Id=="koboldcpp" && Kind!=Kobold))
            throw new InvalidOperationException("Проверьте название и тип движка.");
        if (Port is <1 or >65535) throw new InvalidOperationException("Допустимый порт от 1 до 65535.");
        if (!Path.IsPathFullyQualified(Location) || Location.StartsWith(@"\\") || !Location.EndsWith(".exe",StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("Укажите полный путь к локальному EXE.");
        if (Kind!=Kobold && !Path.GetFileName(Location).Equals(Kind==Studio ? "lms.exe" : "ollama.exe",StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException(Kind==Studio ? "Выберите lms.exe из комплекта LM Studio." : "Выберите ollama.exe.");
        if (Dependencies.Distinct().Count()!=Dependencies.Length ||
            Dependencies.Any(d=>d=="koboldcpp" || !ShellProfile.Shared.ContainsKey(d)))
            throw new InvalidOperationException("Недопустимая зависимость движка.");
    }
    // Throw error if the engine executable file does not exist at the specified path.
    public void RequireFile()
    {
        Validate();
        if (!File.Exists(Location)) throw new InvalidOperationException("Не найден файл · "+Location);
    }
}

internal sealed record EngineCatalog(string ActiveId,EngineProfile[] Profiles)
{
    public EngineProfile Active => Profiles.Single(p=>p.Id==ActiveId);
    // Return default engine catalog with predefined engine profiles.
    public static EngineCatalog Defaults() => new("koboldcpp",[
        new("koboldcpp","KoboldCpp",EngineProfile.Kobold,"",5001,[]),
        new("ollama","Ollama",EngineProfile.Ollama,EngineProfile.DefaultPath(EngineProfile.Ollama),11434,[]),
        new("studio","LM Studio",EngineProfile.Studio,EngineProfile.DefaultPath(EngineProfile.Studio),1234,[])
    ]);
    // Require unique engine names and IDs, the built-in KoboldCpp entry and a valid active profile.
    public void Validate()
    {
        if (Profiles.Select(p=>p.Id).Distinct().Count()!=Profiles.Length ||
            Profiles.Select(p=>p.Name).Distinct(StringComparer.OrdinalIgnoreCase).Count()!=Profiles.Length ||
            !Profiles.Any(p=>p.Id=="koboldcpp"))
            throw new InvalidOperationException("Названия профилей должны быть уникальными.");
        foreach (var p in Profiles) p.Validate();
        _=Active;
    }
    public static EngineCatalog Load(string path) => LoadChecked(path,out _);
    // Load the saved profiles while preserving validation diagnostics.
    internal static EngineCatalog LoadChecked(string path,out string? warning) =>
        ConfigurationFile.Load<EngineCatalog>(path,Defaults,c=>c.Validate(),out warning);
    public void Save(string path) => ConfigurationFile.Save(path,this,c=>c.Validate());
}
