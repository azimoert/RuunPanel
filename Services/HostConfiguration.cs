// Make validated application paths available to runtime services. Centralize lookup so a settings change
// reaches each launcher consistently.

namespace AIControlPanel.Services;

internal static class HostConfiguration
{
    public const string ComfyPort = "8188";
    private static AppSettings _current = AppSettings.CreateDefaults();

    public static AppSettings Current => Volatile.Read(ref _current);
    public static void Apply(AppSettings settings) => Volatile.Write(ref _current, settings);

    public static string LibreChat => Current.LibreChatDirectory;
    public static string ComposeFile => Path.Combine(LibreChat, "docker-compose.yml");
    public static string ComposeOverride => Path.Combine(LibreChat, "docker-compose.override.yml");
    public static string OmniRouteDirectory => Current.OmniRouteDirectory;
    public static string OmniRouteComposeFile => Path.Combine(OmniRouteDirectory, "compose.yaml");
    public const int OmniRoutePort = 20128;
    public static string KoboldExecutable => Current.KoboldExecutable;
    public static string ComfyRoot => Current.ComfyRoot;
    public static string ComfyPython => Current.ComfyPython;
    public static string DockerExecutable => Current.DockerExecutable;
    public static readonly string LogDirectory = Path.Combine(PanelPaths.Data,"logs");

    public static readonly IReadOnlyList<DockerModule> DockerModules =
    [
        new("librechat-api", "LibreChat API", "Чат и вызов инструментов", "api", "http://127.0.0.1:3080/api/config", ["mongodb", "meilisearch", "rag_api"]),
        new("admin-panel", "Панель администрирования", "Веб-панель LibreChat", "admin-panel", "http://127.0.0.1:3000/", ["api"]),
        new("stt-local", "Распознавание речи", "Faster Whisper · локальный Docker-сервис", "stt-local", null, []),
        new("rag-api", "Чтение документов", "RAG API · документы и эмбеддинги", "rag_api", null, ["vectordb"]),
        new("vectordb", "Векторная база", "PostgreSQL + pgvector", "vectordb", null, []),
        new("mongodb", "База чатов", "MongoDB для LibreChat", "mongodb", null, []),
        new("meilisearch", "Поиск LibreChat", "Внутренний поисковый сервис", "meilisearch", null, []),
    ];
}

internal sealed record DockerModule(
    string Id,
    string Title,
    string Subtitle,
    string Service,
    string? HealthUrl,
    IReadOnlyList<string> StartDependencies);

