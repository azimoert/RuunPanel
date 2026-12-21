// Describe paths to local tools and models. Load validated settings or report why the panel must use an
// alternative configuration.



namespace AIControlPanel.Services;

public sealed record AppSettings
{
    public int SchemaVersion { get; init; } = 1;
    public string KoboldExecutable { get; init; } = Path.Combine(PanelPaths.Ai, "Engine", "KoboldCpp", "koboldcpp.exe");
    public string QwenModel { get; init; } = Path.Combine(PanelPaths.Ai, "Models", "LLM", "Qwen3-14B-Q4_K_M.gguf");
    public string ComfyRoot { get; init; } = Path.Combine(PanelPaths.Ai, "Comfy-Installs", "ComfyUI", "ComfyUI");
    public string ComfyPython { get; init; } = Path.Combine(PanelPaths.Ai, "Comfy-Installs", "ComfyUI", "ComfyUI", ".venv", "Scripts", "python.exe");
    public string LibreChatDirectory { get; init; } = Path.Combine(PanelPaths.Ai, "Interfaces", "LibreChat");
    public string OmniRouteDirectory { get; init; } = Path.Combine(PanelPaths.Integrations,"omniroute");
    public string DockerExecutable { get; init; } = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "Docker", "Docker", "resources", "bin", "docker.exe");

    public static AppSettings CreateDefaults() => new();
}

internal sealed class AppSettingsStore
{
    // Validate the settings schema version for compatibility.
    internal static void Validate(AppSettings settings)
    {
        if (settings.SchemaVersion!=1) throw new InvalidDataException("Версия настроек не поддерживается.");
    }

    public string FilePath { get; } = FindSettingsPath();

    // Load application settings, using defaults if the file is invalid or missing.
    public (AppSettings Settings, string? Warning) Load()
    {
        try
        {
            var settings = ConfigurationFile.Load<AppSettings>(FilePath,AppSettings.CreateDefaults,Validate,out var warning);
            var defaults = AppSettings.CreateDefaults();
            settings = settings with
            {
                KoboldExecutable = NonEmpty(settings.KoboldExecutable, defaults.KoboldExecutable),
                QwenModel = NonEmpty(settings.QwenModel, defaults.QwenModel),
                ComfyRoot = NonEmpty(settings.ComfyRoot, defaults.ComfyRoot),
                ComfyPython = NonEmpty(settings.ComfyPython, defaults.ComfyPython),
                LibreChatDirectory = NonEmpty(settings.LibreChatDirectory, defaults.LibreChatDirectory),
                OmniRouteDirectory = NonEmpty(settings.OmniRouteDirectory, defaults.OmniRouteDirectory),
                DockerExecutable = settings.DockerExecutable ?? defaults.DockerExecutable,
            };
            return (settings, warning);
        }
        catch (Exception ex)
        {
            return (AppSettings.CreateDefaults(), $"Не удалось прочитать файл настроек; использованы стандартные пути. {ex.Message}");
        }
    }

    // Save application settings to disk, creating directories as needed.
    public void Save(AppSettings settings)
    {
        var directory = Path.GetDirectoryName(FilePath)!;
        Directory.CreateDirectory(directory);
        ConfigurationFile.Save(FilePath,settings,Validate);
    }

    private static string FindSettingsPath()=>Path.Combine(PanelPaths.Config,"settings.json");

    private static string NonEmpty(string? value, string fallback) => string.IsNullOrWhiteSpace(value) ? fallback : value;
}
