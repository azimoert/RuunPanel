// Read optional, data-only translations next to the executable. Never load code or markup from a pack.
using System.Text.Json;
using System.Text.RegularExpressions;

namespace AIControlPanel;

internal sealed record LanguagePack(string Code,string Name,Dictionary<string,string> Strings,int Unknown=0)
{
    public string Label=>Code.ToUpperInvariant()+" · "+Name;
    public override string ToString()=>Label;
}

internal sealed class LanguagePacks
{
    internal static string Folder=>Path.Combine(Services.PanelPaths.Root,"Languages");
    internal List<LanguagePack> Items {get;}=[new("ru","Русский",new()),new("en","English",new())];
    internal List<string> Errors {get;}=[];
    internal LanguagePack Find(string? code)=>Items.FirstOrDefault(x=>string.Equals(x.Code,code,StringComparison.OrdinalIgnoreCase))
        ?? Items[string.IsNullOrWhiteSpace(code)?0:1];

    // Load language packs from folder, validate files, and report errors.
    internal LanguagePacks(string folder,Dictionary<string,string> source)
    {
        try
        {
            if(!Directory.Exists(folder)) return;
            foreach(var path in Directory.EnumerateFiles(folder,"*.json").Order(StringComparer.OrdinalIgnoreCase))
            {
                var code=Path.GetFileNameWithoutExtension(path).ToLowerInvariant();
                if(code=="template") continue;
                try
                {
                    if(!Regex.IsMatch(code,@"\A[a-z]{2,3}(-[a-z0-9]{2,8}){0,3}\z") || Items.Any(x=>x.Code==code))
                        throw new InvalidDataException("Invalid or reserved language code");
                    Items.Add(Read(path,code,source));
                }
                catch(Exception ex) when(ex is IOException or UnauthorizedAccessException or JsonException or InvalidDataException or ArgumentException)
                {
                    Errors.Add(Path.GetFileName(path)+" · "+ex.Message);
                }
            }
        }
        catch(Exception ex) when(ex is IOException or UnauthorizedAccessException){Errors.Add(ex.Message);}
    }

    // Parse and validate language pack JSON, ensuring structure and content match.
    private static LanguagePack Read(string path,string code,Dictionary<string,string> source)
    {
        var info=new FileInfo(path);
        if(info.LinkTarget!=null || info.Length>2*1024*1024) throw new InvalidDataException("Expected a regular file up to 2 MiB");
        using var stream=File.OpenRead(path);
        using var doc=JsonDocument.Parse(stream,new JsonDocumentOptions {MaxDepth=4});
        var root=doc.RootElement;
        if(root.ValueKind!=JsonValueKind.Object || root.EnumerateObject().Count()!=2 ||
            !root.TryGetProperty("name",out var label) || label.ValueKind!=JsonValueKind.String ||
            !root.TryGetProperty("strings",out var entries) || entries.ValueKind!=JsonValueKind.Object)
            throw new InvalidDataException("Expected name and strings");
        var name=label.GetString()!.Trim();
        if(name.Length is 0 or >60 || name.Any(char.IsControl)) throw new InvalidDataException("Invalid language name");
        int unknown=0;
        var seen=new HashSet<string>(StringComparer.Ordinal);
        var strings=new Dictionary<string,string>(StringComparer.Ordinal);
        foreach(var property in entries.EnumerateObject())
        {
            string key=property.Name;
            if(!seen.Add(key) || property.Value.ValueKind!=JsonValueKind.String)
                throw new InvalidDataException("Duplicate key or non-string value · "+key);
            if(!source.TryGetValue(key,out var english)){unknown++;continue;}
            string text=property.Value.GetString()!;
            if(string.IsNullOrWhiteSpace(text) || text==english) continue;
            if(text.Length>Math.Max(128,english.Length*8) || text.Any(c=>char.IsControl(c) && c is not ('\n' or '\r' or '\t')))
                throw new InvalidDataException("Invalid text · "+key);
            // File picker patterns are executable UI syntax. Only the displayed descriptions may change.
            if(english.Contains('|') && english.Contains("*.") &&
                (text.Split('|').Length!=english.Split('|').Length ||
                 !text.Split('|').Where((_,i)=>i%2==1).SequenceEqual(english.Split('|').Where((_,i)=>i%2==1))))
                throw new InvalidDataException("Keep file patterns unchanged · "+key);
            strings[key]=text;
        }
        return new(code,name,strings,unknown);
    }
}
