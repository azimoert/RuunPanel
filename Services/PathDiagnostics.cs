// Check local files and installation layouts before launch. Return actionable findings when a required
// executable or project file is missing.

using System.Text.Json;

namespace AIControlPanel.Services;

internal static class PathDiagnostics
{
    // Check a file or directory path for validity, including existence, type, and access rights.
    public static string? Check(string label, string path, bool directory = false)
    {
        if (string.IsNullOrWhiteSpace(path)) return $"[PATH_EMPTY] {label} · путь не задан.";
        try
        {
            var isFolder = File.GetAttributes(path).HasFlag(FileAttributes.Directory);
            return isFolder == directory ? null : $"[PATH_TYPE] {label} · ожидалось {(directory ? "указание папки" : "имя файла")} · {path}";
        }
        catch (UnauthorizedAccessException) { return $"[ACCESS_DENIED] {label} · нет доступа · {path}"; }
        catch (DirectoryNotFoundException) { return $"[DIR_MISSING] {label} · не найдена папка · {(directory ? path : Path.GetDirectoryName(path))}"; }
        catch (FileNotFoundException)
        {
            if (directory) return $"[DIR_MISSING] {label} · не найдена папка · {path}";
            return Path.GetExtension(path).Equals(".exe", StringComparison.OrdinalIgnoreCase)
                ? $"[EXE_MISSING] {label} · не найден исполняемый файл · {path}"
                : $"[FILE_MISSING] {label} · не найден файл · {path}";
        }
        catch (Exception ex) when (ex is IOException or ArgumentException or NotSupportedException)
        { return $"[PATH_ERROR] {label} · {path} · {ex.Message}"; }
    }

    // Validate a KoboldCpp preset file, ensuring it is a valid JSON object with required properties.
    public static string? Preset(string path)
    {
        if (Check("KoboldCpp · пресет", path) is string issue) return issue;
        try
        {
            using var json = JsonDocument.Parse(File.ReadAllText(path));
            if (json.RootElement.ValueKind != JsonValueKind.Object) return $"[PRESET_INVALID] {path}";
            if (json.RootElement.TryGetProperty("model_param", out var model) && model.ValueKind == JsonValueKind.String &&
                model.GetString() is string name && name.EndsWith(".gguf", StringComparison.OrdinalIgnoreCase))
                return Check("KoboldCpp · модель пресета", Path.GetFullPath(name, Path.GetDirectoryName(path)!));
            return null;
        }
        catch (JsonException) { return $"[PRESET_INVALID] KoboldCpp · повреждён JSON · {path}"; }
        catch (UnauthorizedAccessException) { return $"[ACCESS_DENIED] KoboldCpp · {path}"; }
        catch (Exception ex) when (ex is IOException or ArgumentException or NotSupportedException)
        { return $"[PATH_ERROR] KoboldCpp · {path} · {ex.Message}"; }
    }

    // Check if Docker is available, either via a specified path or the system PATH environment.
    public static string? Docker()
    {
        var path = HostConfiguration.DockerExecutable;
        if (!string.IsNullOrWhiteSpace(path)) return Check("Docker", path);
        return (Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator)
            .Any(dir => dir.Length > 0 && File.Exists(Path.Combine(dir.Trim('"'), "docker.exe")))
            ? null : "[EXE_MISSING] Docker · docker.exe не найден в PATH.";
    }

    // Check ComfyUI paths for validity, including the root directory, Python path, and main file.
    public static string? Comfy() =>
        Check("ComfyUI", HostConfiguration.ComfyRoot, true) ??
        Check("ComfyUI · Python", HostConfiguration.ComfyPython) ??
        Check("ComfyUI", Path.Combine(HostConfiguration.ComfyRoot, "main.py"));

    // Throw an exception if a path validation error is detected and not already handled.
    public static void Require(string? error)
    {
        if (error != null) throw new InvalidOperationException(error);
    }
}
