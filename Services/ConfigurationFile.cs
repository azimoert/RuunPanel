// Share configuration parsing, validation and replacement across feature stores. Preserve a usable
// previous copy when writing new settings.

using System.Text.Json;

namespace AIControlPanel.Services;

internal static class ConfigurationFile
{
    private static readonly JsonSerializerOptions Options = new()
    {
        WriteIndented = true, IgnoreReadOnlyProperties = true, PropertyNameCaseInsensitive = true
    };

    private static bool Invalid(Exception ex) => ex is JsonException or InvalidDataException
        or InvalidOperationException or ArgumentException or NullReferenceException;

    private static T Read<T>(string path, Action<T> validate) where T : class
        => Parse(File.ReadAllText(path),validate);

    // Deserialize and validate configuration data from a string.
    internal static T Parse<T>(string text, Action<T> validate) where T : class
    {
        var data = JsonSerializer.Deserialize<T>(PortableConfig.Map<T>(text,true), Options)
            ?? throw new InvalidDataException("Пустая конфигурация.");
        validate(data);
        return data;
    }

    // Load configuration data, using a backup if the main file is invalid.
    public static T Load<T>(string path, Func<T> defaults, Action<T> validate, out string? warning) where T : class
    {
        warning = null;
        if (!File.Exists(path) && !File.Exists(path+".bak")) return defaults();
        try { return Read(path, validate); }
        catch (Exception ex) when ((Invalid(ex) || ex is FileNotFoundException) && File.Exists(path+".bak"))
        {
            var backup = Read(path+".bak", validate);
            warning = $"Загружена копия {Path.GetFileName(path)}.bak. Основной файл оставлен без изменений.";
            return backup;
        }
    }

    // Read back the staged configuration before replacing the original and keeping a backup.
    public static void Save<T>(string path, T data, Action<T> validate) where T : class
    {
        validate(data);
        var temp = path+"."+Guid.NewGuid().ToString("N")+".tmp";
        try
        {
            File.WriteAllText(temp, PortableConfig.Map<T>(JsonSerializer.Serialize(data,Options),false));
            _ = Read(temp,validate);
            if (!File.Exists(path)) { File.Move(temp,path); return; }
            var backup = path+".bak";
            try { _ = Read(path,validate); }
            catch (Exception ex) when (Invalid(ex))
            {
                // Never rotate a broken primary over a recoverable backup.
                backup = path+".invalid-"+Guid.NewGuid().ToString("N");
            }
            File.Replace(temp,path,backup);
        }
        finally { if (File.Exists(temp)) File.Delete(temp); }
    }
}
