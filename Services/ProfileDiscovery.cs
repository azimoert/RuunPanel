// Return candidates for the user to review before saving.
// Discover known layouts without running programs or traversing user drives.
namespace AIControlPanel.Services;

internal sealed record SetupMatch(string Key,string Label,string Current,string[] Options,string Hint)
{
    public bool Configured=>Options.Contains(Current,StringComparer.OrdinalIgnoreCase);
}

internal static class ProfileDiscovery
{
    // Determine whether the setup wizard should open automatically.
    public static bool FirstRun(string settings,string desktop)=>
        !new[]{settings,desktop,settings+".bak",desktop+".bak"}.Any(File.Exists);

    // Scan specified directories for application settings and file matches, including Git and Python
    // locations.
    public static SetupMatch[] Scan(AppSettings current,string? folder)
    {
        var defaults=AppSettings.CreateDefaults();
        var roots=new[]{folder,PanelPaths.Root,PanelPaths.Ai,PanelPaths.Integrations,
            Path.Combine(PanelPaths.Root,"tools"),Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData)}
            .Where(p=>Local(p)).Select(p=>p!).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        var path=(Environment.GetEnvironmentVariable("PATH")??"").Split(Path.PathSeparator)
            .Select(p=>p.Trim().Trim('"')).Where(Local).Take(128).ToArray();
        static bool Local(string? p)=>!string.IsNullOrWhiteSpace(p) && Path.IsPathFullyQualified(p) &&
            !p.StartsWith(@"\\") && !p.StartsWith("//") && !p.EndsWith(@"\WindowsApps",StringComparison.OrdinalIgnoreCase);
        IEnumerable<string> Locations(params string[] names)=>roots.SelectMany(r=>names.Select(n=>Path.Combine(r,n)));
        IEnumerable<string> Exes(string name)=>path.Select(r=>Path.Combine(r,name));
        static string[] Valid(IEnumerable<string> candidates,Func<string,bool> valid)=>candidates.Where(Local)
            .Where(valid).Select(Path.GetFullPath).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        SetupMatch FileMatch(string key,string title,string old,string hint,IEnumerable<string> options)=>
            new(key,title,old,Valid(options.Prepend(old),File.Exists),hint);
        SetupMatch DirectoryMatch(string key,string title,string old,string hint,IEnumerable<string> options,params string[] files)=>
            new(key,title,old,Valid(options.Prepend(old),root=>files.All(f=>File.Exists(Path.Combine(root,f)))),hint);

        var comfy=DirectoryMatch("ComfyRoot","ComfyUI",current.ComfyRoot,"Папка с main.py",
            Locations("","ComfyUI",@"ComfyUI_windows_portable\ComfyUI",@"Comfy-Installs\ComfyUI\ComfyUI").Append(defaults.ComfyRoot),"main.py");
        var python=comfy.Options.Concat(roots).SelectMany(r=>new[]{@".venv\Scripts\python.exe",@"venv\Scripts\python.exe",
            @"python_embeded\python.exe",@"..\python_embeded\python.exe"}.Select(n=>Path.Combine(r,n)));
        var downloads=Path.Combine(PanelPaths.Data,"downloads","koboldcpp");
        var models=Locations(@"Models\LLM","models").Concat(folder==null?[]:[folder]).SelectMany(GgufFiles);
        return [
            FileMatch("KoboldExecutable","KoboldCpp",current.KoboldExecutable,"Нужен koboldcpp.exe",
                Locations("koboldcpp.exe",@"KoboldCpp\koboldcpp.exe",@"Engine\KoboldCpp\koboldcpp.exe").Concat(Exes("koboldcpp.exe")).Concat(DownloadedKobold(downloads)).Append(defaults.KoboldExecutable)),
            FileMatch("QwenModel","Модель GGUF",current.QwenModel,"Укажите каталог моделей. Модели не скачиваются.",models.Append(defaults.QwenModel)),
            comfy,
            FileMatch("ComfyPython","Python для ComfyUI",current.ComfyPython,"Проверьте соответствие выбранной установке ComfyUI",python.Append(defaults.ComfyPython)),
            DirectoryMatch("LibreChatDirectory","LibreChat",current.LibreChatDirectory,"Нужны docker-compose.yml и docker-compose.override.yml",
                Locations("","LibreChat",@"Interfaces\LibreChat").Append(defaults.LibreChatDirectory),"docker-compose.yml","docker-compose.override.yml"),
            DirectoryMatch("OmniRouteDirectory","OmniRoute",current.OmniRouteDirectory,"Нужен compose.yaml проекта OmniRoute",
                Locations("omniroute",@"integrations\omniroute").Concat(roots.Where(r=>Path.GetFileName(Path.TrimEndingDirectorySeparator(r)).Equals("omniroute",StringComparison.OrdinalIgnoreCase))).Append(defaults.OmniRouteDirectory),"compose.yaml"),
            FileMatch("DockerExecutable","Docker CLI",current.DockerExecutable,"Нужен docker.exe и настроенный Docker Desktop",
                Locations("docker.exe",@"Docker\resources\bin\docker.exe").Concat(Exes("docker.exe")).Append(defaults.DockerExecutable)),
            FileMatch("","Ollama","","Настраивается в разделе «Движки»",
                Locations("ollama.exe",@"Ollama\ollama.exe",@"Programs\Ollama\ollama.exe").Concat(Exes("ollama.exe")).Append(EngineProfile.DefaultPath(EngineProfile.Ollama))),
            FileMatch("","LM Studio CLI","","Настраивается в разделе «Движки»",
                Locations("lms.exe").Concat(Exes("lms.exe")).Append(EngineProfile.DefaultPath(EngineProfile.Studio))),
            FileMatch("","Git","","Для обслуживания проектов",Exes("git.exe").Concat(Locations(@"Git\cmd\git.exe"))),
            FileMatch("","Python","","Для обслуживания нужен Python 3.12+",
                Locations(@"python\python.exe").Concat(Exes("python.exe")))
        ];
    }

    // List directories containing koboldcpp.exe in a given folder, ignoring access exceptions.
    private static string[] DownloadedKobold(string folder)
    {
        try { return Directory.EnumerateDirectories(folder).Take(100).Select(d=>Path.Combine(d,"koboldcpp.exe")).ToArray(); }
        catch(Exception ex) when(ex is IOException or UnauthorizedAccessException) { return []; }
    }

    // List all .gguf files in a given folder, ignoring access exceptions.
    private static string[] GgufFiles(string folder)
    {
        try { return Directory.EnumerateFiles(folder,"*.gguf").Take(100).ToArray(); }
        catch(Exception ex) when(ex is IOException or UnauthorizedAccessException) { return []; }
    }
}
