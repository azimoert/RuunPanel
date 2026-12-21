// Record generation snapshots and match them to output files. Rebuild repeats against trusted workflows
// and check that recorded inputs still match.

using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace AIControlPanel.Services;

internal sealed record GenerationJob(string Id,DateTime Created,GenerationProfile Profile,string Prompt,
    string Reference,string Fingerprint,string[] Prefixes,string State)
{
    public DateTime? FinishedUtc {get;init;}
    public string? ReferenceHash {get;init;}
    // Generate a hash for an image file under a specified root path.
    private static string ImageHash(string root,string relative)
    {
        using var file=File.OpenRead(GenerationPlan.Under(Path.Combine(root,"input"),relative));
        return Convert.ToHexString(SHA256.HashData(file));
    }
    // Bind the request to the current reference file contents.
    internal GenerationJob WithReferenceHash(string root)=>string.IsNullOrEmpty(Reference) ? this :
        this with { ReferenceHash=ImageHash(root,Reference) };

    // Capture generation job details from a profile and plan.
    internal static GenerationJob Capture(GenerationProfile profile,string prompt,string reference,GenerationPlan plan)
    {
        var prefixes=plan.Graph.Select(n=>n.Value).OfType<JsonObject>()
            .Where(n=>n["class_type"]?.ToString() is "SaveImage" or "SaveVideo")
            .Select(n=>Path.GetFileName(n["inputs"]!["filename_prefix"]!.ToString())).ToArray();
        return new("",DateTime.UtcNow,profile,prompt,plan.Reference ? reference : "",Hash(plan.Graph),prefixes,"Принято");
    }

    // Modify a JSON graph to normalize image and save node properties.
    private static JsonObject Normalize(JsonObject graph)
    {
        var clone=graph.DeepClone().AsObject();
        foreach(var (_,node) in clone)
        {
            if(node?["class_type"]?.ToString()=="LoadImage") node.AsObject().Remove("is_changed");
            if(node?["class_type"]?.ToString() is "SaveImage" or "SaveVideo")
                node["inputs"]!["filename_prefix"]="ruun";
        }
        return clone;
    }
    private static string Hash(JsonObject graph)=>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(Normalize(graph).ToJsonString())));

    // Called after validating the source job. Preserve the reference check and isolate profile edits.
    internal GenerationJob Variant(string prompt,Dictionary<string,string> values,string root)
    {
        if(string.IsNullOrWhiteSpace(prompt)) throw new InvalidDataException("Введите запрос.");
        var copy=Profile with {Parameters=new(values)};
        var plan=GenerationPlan.Configure(copy.Workflow,root,Reference,prompt.Trim(),copy.Models,copy.Parameters);
        if(plan.Errors.Length>0) throw new InvalidOperationException(string.Join("\n",plan.Errors));
        return Capture(copy,prompt.Trim(),Reference,plan) with {ReferenceHash=ReferenceHash};
    }

    // Rebuild a generation plan from a catalog and verify reference integrity.
    internal GenerationPlan Rebuild(GenerationCatalog catalog,string root)
    {
        var trusted=catalog.Profiles.FirstOrDefault(p=>p.Id==Profile.Id &&
            p.Workflow.Equals(Profile.Workflow,StringComparison.OrdinalIgnoreCase))
            ?? throw new InvalidOperationException("Исходный профиль удалён или путь к workflow изменился.");
        var plan=GenerationPlan.Configure(trusted.Workflow,root,Reference,Prompt,Profile.Models,Profile.Parameters);
        if(Hash(plan.Graph)!=Fingerprint) throw new InvalidOperationException("Workflow изменился. Откройте профиль и проверьте параметры.");
        if(plan.Errors.Length>0) throw new InvalidOperationException(string.Join("\n",plan.Errors));
        if(ReferenceHash!=null && !ReferenceHash.Equals(ImageHash(root,Reference),StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("Исходное изображение изменилось. Проверьте файл в input.");
        return plan;
    }

    // Match the graph to a known workflow before reconstructing its prompt and reference.
    internal static GenerationJob? Recover(JsonObject graph,GenerationCatalog catalog,string root,DateTime date,out string prompt)
    {
        prompt=graph.Select(n=>n.Value).OfType<JsonObject>().FirstOrDefault(n=>n["class_type"]?.ToString()=="CLIPTextEncode")?["inputs"]?["text"]?.ToString() ?? "";
        foreach(var profile in catalog.Profiles)
        {
            try
            {
                var original=GenerationPlan.ReadGraph(profile.Workflow);
                if(original.Count!=graph.Count || original.Any(n=>!graph.ContainsKey(n.Key))) continue;
                string text="",reference="";
                string? checksum=null;
                foreach(var (id,node) in original)
                {
                    if(node?["class_type"]?.ToString()=="CLIPTextEncode" && node["inputs"]?["text"]?.ToString()=="")
                        text=graph[id]?["inputs"]?["text"]?.ToString() ?? "";
                    if(node?["class_type"]?.ToString()=="LoadImage")
                    {
                        reference=graph[id]?["inputs"]?["image"]?.ToString() ?? "";
                        if(graph[id]?["is_changed"] is JsonArray changes && changes.Count>0 && changes[0]?.ToString() is { Length:64 } hash)
                            checksum=hash;
                    }
                }
                if(string.IsNullOrWhiteSpace(text)) continue;
                var plan=GenerationPlan.Read(profile.Workflow,root,reference,text);
                if(!JsonNode.DeepEquals(Normalize(graph),Normalize(plan.Graph))) continue;
                prompt=text;
                var snapshot=new GenerationProfile(profile.Id,profile.Name,profile.Workflow);
                return Capture(snapshot,text,reference,plan) with {Created=date,State="Из файла",ReferenceHash=checksum};
            }
            catch(Exception ex) when(ex is not OutOfMemoryException) { continue; }
        }
        return null;
    }
}

internal sealed record GalleryEntry(string? FilePath,DateTime Created,string Prompt,GenerationJob? Job,string Status)
{
    public bool Video=>FilePath!=null && Path.GetExtension(FilePath).Equals(".mp4",StringComparison.OrdinalIgnoreCase);
    public string Kind=>FilePath==null ? "Запрос" : Video ? "Видео" : "Фото";
    public string Title=>Job?.Profile.Name ?? Path.GetFileName(FilePath) ?? "Без названия";
    public string Caption=>$"{Kind}  ·  {Created.ToLocalTime():dd.MM.yy HH:mm}";
}

internal sealed class GenerationHistory(string root,string storage)
{
    internal string DraftPath=>Path.Combine(storage,"draft","generation.json");
    // Key history by the ComfyUI root, using a relative identity for bundled installations.
    internal static GenerationHistory Current()
    {
        var root=HostConfiguration.ComfyRoot;
        var full=Path.GetFullPath(root);
        var identity=PanelPaths.Portable && full.StartsWith(PanelPaths.Root+Path.DirectorySeparatorChar,StringComparison.OrdinalIgnoreCase)
            ? Path.GetRelativePath(PanelPaths.Root,full) : full;
        var key=Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(identity.ToUpperInvariant())))[..16];
        if(PanelPaths.Portable) return new(root,Path.Combine(PanelPaths.Data,"history",key));
        return new(root,Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"RuunPanel","History",key));
    }

    // Validate the job ID before using it as a history file name.
    internal void Save(GenerationJob job)
    {
        if(!Guid.TryParse(job.Id,out var id)) throw new InvalidDataException("Нет номера задания.");
        Directory.CreateDirectory(storage);
        var target=Path.Combine(storage,id.ToString("N")+".json");
        var temp=target+"."+Guid.NewGuid().ToString("N")+".tmp";
        try
        {
            File.WriteAllText(temp,PortableConfig.Map<GenerationJob>(JsonSerializer.Serialize(job),false));
            File.Move(temp,target,true);
        }
        finally { if(File.Exists(temp)) File.Delete(temp); }
    }

    // Scan storage directory for generation jobs and build gallery entries with metadata and state.
    internal List<GalleryEntry> Scan(GenerationCatalog catalog,CancellationToken token)
    {
        var rows=new List<GalleryEntry>();
        var jobs=new List<GenerationJob>();
        var indexed=new Dictionary<string,GenerationJob>(StringComparer.OrdinalIgnoreCase);
        var found=new HashSet<string>();
        if(Directory.Exists(storage))
        foreach(var path in Directory.EnumerateFiles(storage,"*.json"))
        {
            token.ThrowIfCancellationRequested();
            try
            {
                if(new FileInfo(path).Length>8*1024*1024) continue;
                var job=JsonSerializer.Deserialize<GenerationJob>(PortableConfig.Map<GenerationJob>(File.ReadAllText(path),true));
                if(job?.Profile?.Models==null || !job.Profile.Models.Valid() || job.Profile.Parameters==null ||
                   job.Prompt==null || job.Prefixes==null || job.Reference==null || !Guid.TryParse(job.Id,out _)) continue;
                foreach(var prefix in job.Prefixes) indexed[prefix]=job;
                jobs.Add(job);
            }
            catch(Exception ex) when(ex is IOException or UnauthorizedAccessException or JsonException or ArgumentException) { }
        }
        var dir=Path.Combine(root,"output","ruun");
        if(Directory.Exists(dir))
        foreach(var path in Directory.EnumerateFiles(dir))
        {
            token.ThrowIfCancellationRequested();
            if(Path.GetExtension(path).ToLowerInvariant() is not (".png" or ".jpg" or ".jpeg" or ".mp4")) continue;
            try
            {
                var file=new FileInfo(path);
                if(file.Attributes.HasFlag(FileAttributes.ReparsePoint)) continue;
                var date=file.LastWriteTimeUtc;
                var prompt="";
                if(indexed.TryGetValue(file.Name.Split('_')[0],out var job))
                {
                    found.Add(job.Id);
                    prompt=job.Prompt;
                }
                else if(GalleryMetadata.Read(path) is {} graph)
                    job=GenerationJob.Recover(graph,catalog,root,date,out prompt);
                rows.Add(new(path,date,prompt,job,job==null ? "Нет данных для точного повтора" : "Готово"));
            }
            catch(Exception ex) when(ex is not OutOfMemoryException)
            { rows.Add(new(path,DateTime.MinValue,"",null,"Не удалось прочитать метаданные")); }
        }
        rows.AddRange(jobs.Where(j=>!found.Contains(j.Id)).Select(j=>new GalleryEntry(null,j.Created,j.Prompt,j,
            j.State=="Готово" ? "Файл не найден" : j.State)));
        return rows.OrderByDescending(r=>r.Created).ToList();
    }
}
