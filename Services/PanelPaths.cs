// Resolve the application, configuration and data roots. Portable builds and temporary recovery sessions
// must remain independent of the developer's directory layout.

namespace AIControlPanel.Services;

internal static class PanelPaths
{
    private static readonly string Runtime=Path.GetDirectoryName(typeof(PanelPaths).Assembly.Location)!;
    // Keep loose DLL probes and older flat builds rooted in their own directory.
    public static readonly string Root=Path.GetFileName(Runtime).Equals("app",StringComparison.OrdinalIgnoreCase)
        && Directory.GetParent(Runtime) is {} parent && File.Exists(Path.Combine(parent.FullName,"AIControlPanel.exe"))
        ? parent.FullName : Runtime;
    // A diagnostic session has its own data root and never saves over the normal profile.
    public static readonly bool Safe=Environment.GetCommandLineArgs().Skip(1).Contains("--safe",StringComparer.OrdinalIgnoreCase);
    private static readonly DirectoryInfo? Project=Safe?null:FindProject();
    public static bool Portable=>Project==null;
    public static readonly string Data=Safe?Directory.CreateTempSubdirectory("RuunSafe-").FullName:Portable?WritableRoot():Project!.FullName;
    public static readonly string Config=Portable?Path.Combine(Data,"config"):Data;
    public static readonly string Ai=Portable?Path.Combine(Root,"AI"):Path.GetFullPath(Path.Combine(Data,"..",".."));
    public static readonly string Integrations=Path.Combine(Portable?Root:Project!.Parent!.FullName,"integrations");
    public static readonly string Backups=Portable?Path.Combine(Data,"backups"):Path.Combine(Ai,"Data","RuunBackups");
    public static readonly string Reports=Path.Combine(Data,"reports");
    public static readonly string SystemDrive=Path.GetPathRoot(Environment.SystemDirectory)!;
    public static readonly string ProjectDrive=Path.GetPathRoot(Ai)!;

    // Find the project directory based on specific file and folder structure.
    private static DirectoryInfo? FindProject()
    {
        if(File.Exists(Path.Combine(Runtime,"ruun.portable")) || File.Exists(Path.Combine(Root,"ruun.portable"))) return null;
        for(var d=new DirectoryInfo(Root); d!=null; d=d.Parent)
            if(File.Exists(Path.Combine(d.FullName,"AIControlPanel.csproj")) &&
                d.Parent?.Name.Equals("CODEX",StringComparison.OrdinalIgnoreCase)==true &&
                d.Parent.Parent?.Name.Equals("AI",StringComparison.OrdinalIgnoreCase)==true) return d;
        return null;
    }

    // Determine a writable root path using a temporary file or fallback location.
    private static string WritableRoot()
    {
        try
        {
            using var probe=new FileStream(Path.Combine(Root,".ruun-"+Guid.NewGuid().ToString("N")),
                FileMode.CreateNew,FileAccess.Write,FileShare.None,1,FileOptions.DeleteOnClose);
            return Root;
        }
        catch(Exception e) when(e is IOException or UnauthorizedAccessException)
        {
            return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"RuunPanel","Data");
        }
    }

    // Create necessary directories for configuration and logs if in portable mode.
    public static void Prepare()
    {
        if(!Portable) return;
        foreach(var folder in new[]{"config","logs","history","reports","backups","cache"})
            Directory.CreateDirectory(Path.Combine(Data,folder));
    }

    // Locate Python executable in tools or system PATH for worker processes.
    public static string WorkerPython()
    {
        var python=Path.Combine(Root,"tools","python","python.exe");
        if(File.Exists(python)) return python;
        foreach(var part in (Environment.GetEnvironmentVariable("PATH")??"").Split(';'))
        {
            var dir=part.Trim().Trim('"');
            if(!Path.IsPathFullyQualified(dir) || dir.StartsWith(@"\\") || dir.EndsWith(@"\WindowsApps",StringComparison.OrdinalIgnoreCase)) continue;
            var file=Path.Combine(dir,"python.exe");
            if(File.Exists(file)) return file;
        }
        throw new FileNotFoundException("Для обслуживания нужен Python 3.12+ в PATH или tools\\python\\python.exe. См. README.md.");
    }
}
