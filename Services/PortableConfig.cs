// Convert eligible local paths to portable references and resolve them on load. Reject references that
// escape the expected root.

using System.Text.Json;
using System.Text.Json.Nodes;

namespace AIControlPanel.Services;

// Only transform known file references. Never rewrite prompts, labels or URLs.
internal static class PortableConfig
{
    private const string Prefix="@ruun/";
    // Resolve @ruun references inside the portable root and leave external paths unchanged.
    private static string ConvertPath(string value,bool reading)
    {
        if(reading)
        {
            if(!value.StartsWith(Prefix,StringComparison.Ordinal)) return value;
            var suffix=value[Prefix.Length..];
            if(Path.IsPathRooted(suffix) || suffix.Contains(':')) throw new InvalidDataException("Недопустимый путь @ruun.");
            var full=Path.GetFullPath(suffix,PanelPaths.Root);
            if(!full.StartsWith(PanelPaths.Root+Path.DirectorySeparatorChar,StringComparison.OrdinalIgnoreCase)
                && !full.Equals(PanelPaths.Root,StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("Путь выходит за пределы папки Ruun.");
            return full;
        }
        if(!Path.IsPathFullyQualified(value) || !value.StartsWith(PanelPaths.Root+Path.DirectorySeparatorChar,StringComparison.OrdinalIgnoreCase)) return value;
        var local=Path.GetRelativePath(PanelPaths.Root,value);
        return local.StartsWith("..",StringComparison.Ordinal) ? value : Prefix+local.Replace('\\','/');
    }

    // Map JSON text using portable path conversion, applying only to specific configuration types.
    public static string Map<T>(string text,bool reading)
    {
        if(!PanelPaths.Portable || reading && !text.Contains("@ruun",StringComparison.Ordinal)) return text;
        var type=typeof(T);
        if(type!=typeof(AppSettings) && type!=typeof(ModelLibrary) && type!=typeof(TaskBook) &&
           type!=typeof(ShellCatalog) && type!=typeof(EngineCatalog) && type!=typeof(GenerationCatalog) &&
           type!=typeof(GenerationDraft) && type!=typeof(GenerationJob) && type!=typeof(AddonCatalog)) return text;
        var node=JsonNode.Parse(text) ?? throw new InvalidDataException("Пустые настройки.");
        Walk(node,path=>ConvertPath(path,reading));
        return node.ToJsonString(new JsonSerializerOptions{WriteIndented=true});
    }

    // Exchange paths by role, including development layouts where AI is outside the EXE folder.
    internal static string Exchange(string text,bool importing)
    {
        var node=JsonNode.Parse(text) ?? throw new InvalidDataException("Пустые настройки.");
        // Match the most specific root first, regardless of which layout is active.
        var roots=new[]{("@integrations/",PanelPaths.Integrations),("@ai/",PanelPaths.Ai),("@ruun/",PanelPaths.Root)}
            .OrderByDescending(pair=>pair.Item2.Length).ToArray();
        Walk(node,value=>{
            if(string.IsNullOrEmpty(value)) return value;
            if(!importing && value.StartsWith(Prefix,StringComparison.Ordinal)) value=ConvertPath(value,true);
            foreach(var (marker,origin) in roots)
            {
                if(importing && value.StartsWith(marker,StringComparison.Ordinal))
                {
                    var tail=value[marker.Length..];
                    if(Path.IsPathRooted(tail) || tail.Contains(':') || tail.Split('/','\\').Contains(".."))
                        throw new InvalidDataException("Недопустимый относительный путь.");
                    var full=Path.GetFullPath(tail.Length==0?".":tail,origin);
                    if(!full.Equals(origin,StringComparison.OrdinalIgnoreCase) && !full.StartsWith(origin+Path.DirectorySeparatorChar,StringComparison.OrdinalIgnoreCase))
                        throw new InvalidDataException("Путь выходит за пределы каталога.");
                    return PanelPaths.Portable?ConvertPath(full,false):full;
                }
                if(!importing && Path.IsPathFullyQualified(value))
                {
                    var full=Path.GetFullPath(value);
                    if(full.Equals(origin,StringComparison.OrdinalIgnoreCase)) return marker;
                    if(full.StartsWith(origin+Path.DirectorySeparatorChar,StringComparison.OrdinalIgnoreCase))
                        return marker+Path.GetRelativePath(origin,full).Replace('\\','/');
                }
            }
            return value;
        });
        return node.ToJsonString(new JsonSerializerOptions{WriteIndented=true});
    }

    // Recursively walk a JSON node, converting paths using a mapping function where applicable.
    private static void Walk(JsonNode node,Func<string,string> map)
    {
        if(node is JsonArray array)
        {
            foreach(var child in array) if(child!=null) Walk(child,map);
            return;
        }
        if(node is not JsonObject obj) return;
        foreach(var (name,child) in obj.ToArray())
        {
            if(child==null) continue;
            if(name.StartsWith("GGUF|",StringComparison.Ordinal) && child is JsonValue)
            {
                var mapped="GGUF|"+map(name[5..]);
                if(mapped!=name) { obj.Remove(name); obj.Add(mapped,child); }
            }
            else if(name=="Folders" && child is JsonArray paths)
            {
                for(int i=0;i<paths.Count;i++)
                    if(paths[i] is JsonValue v && v.TryGetValue<string>(out var path)) paths[i]=map(path);
            }
            else if(child is JsonValue value && value.TryGetValue<string>(out var raw))
            {
                if(name is "KoboldExecutable" or "QwenModel" or "ComfyRoot" or "ComfyPython" or
                    "LibreChatDirectory" or "OmniRouteDirectory" or "DockerExecutable" or "FilePath" or
                    "Workflow" or "Data" or "Target" || name=="Key" && obj["Source"]?.ToString()=="GGUF")
                    obj[name]=map(raw);
            }
            else Walk(child,map);
        }
    }
}
