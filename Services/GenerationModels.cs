// Exercise model discovery and compatibility with sample assets. Check how model and adapter choices
// affect a workflow.

using System.Text.Json;
using System.Text.Json.Nodes;

namespace AIControlPanel.Services;

internal sealed record ModelSlot(string Key,string Field,string Label,string Original);
internal sealed record GenerationAsset(string Category,string Name,string Path,long Bytes)
{
    public string Caption=>$"{GenerationModels.Labels[Category]} · {Name}   ·   {Bytes/1073741824d:0.00} GiB";
}

internal sealed record GenerationSelection
{
    public Dictionary<string,string> Replacements {get;init;}=new();
    public string? Adapter {get;init;}
    public double Strength {get;init;}=0.8;
    public bool Valid()=>Replacements!=null && Replacements.Values.All(v=>!string.IsNullOrWhiteSpace(v)) &&
        double.IsFinite(Strength) && Strength is >=-2 and <=2;
}

internal static class GenerationModels
{
    internal static readonly Dictionary<string,string> Labels=new()
    {
        ["unet_name"]="Диффузионная модель",["ckpt_name"]="Чекпойнт",["clip_name"]="Текстовый энкодер",
        ["vae_name"]="VAE",["lora_name"]="LoRA",["control_net_name"]="ControlNet",
        ["clip_vision_name"]="CLIP Vision",["upscale_model"]="Апскейлер"
    };
    public static string Category(string key)=>key.StartsWith("clip_name",StringComparison.Ordinal) ? "clip_name" : key;
    // Extract model slots from a graph by parsing inputs and categorizing them with labels.
    public static List<ModelSlot> Slots(JsonObject graph)
    {
        var result=new List<ModelSlot>();
        foreach(var (id,node) in graph)
        {
            if(node is not JsonObject obj || obj["inputs"] is not JsonObject args) continue;
            foreach(var (key,value) in args)
                if(Labels.TryGetValue(Category(key),out var label) && value is JsonValue v && v.TryGetValue<string>(out var name))
                    result.Add(new(id+"/"+key,key,label+" · "+id+" · "+key,name));
        }
        return result;
    }

    // Scan model files in a directory, collect assets, and report issues like access errors or invalid files.
    internal static (GenerationAsset[] Items,string[] Issues) Scan(string root)
    {
        var items=new List<GenerationAsset>();
        var issues=new List<string>();
        var seen=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var options=new EnumerationOptions { RecurseSubdirectories=true, MaxRecursionDepth=24,
            AttributesToSkip=FileAttributes.ReparsePoint,IgnoreInaccessible=true };
        foreach(var (category,dirs) in GenerationPlan.Folders)
        foreach(var dir in dirs)
        {
            var folder=Path.Combine(root,"models",dir);
            if(!Directory.Exists(folder)) continue;
            try
            {
                foreach(var path in Directory.EnumerateFiles(folder,"*.safetensors",options))
                {
                    var name=Path.GetRelativePath(folder,path);
                    if(!seen.Add(category+"/"+name)) { issues.Add("Дублируется · "+name); continue; }
                    items.Add(new(category,name,path,new FileInfo(path).Length));
                }
            }
            catch(Exception ex) when(ex is IOException or UnauthorizedAccessException) { issues.Add(ex.Message); }
        }
        return (items.OrderBy(m=>m.Name,StringComparer.OrdinalIgnoreCase).ToArray(),issues.ToArray());
    }

    // Classify a model name into a family based on keywords like "Wan," "SDXL," or "Flux.".
    private static string Family(string name)
    {
        var s=name.ToLowerInvariant();
        if(s.Contains("upsampler")) return "Upsampler";
        if(s.Contains("wan2") || s.Contains("wan_2") || s.Contains("wan-") || s.Contains("wan_") || s.Contains("umt5") || s=="wan") return "Wan";
        if(s.Contains("moss") || s.Contains("qwen3.5_9b")) return "MOSS";
        if(s.Contains("flux3") || s.Contains("f3-image") || s.Contains("klein") || s.Contains("qwen3vl_4b")) return "Klein";
        if(s.Contains("sdxl") || s.Contains("sd_xl")) return "SDXL";
        if(s.Contains("flux.1") || s.Contains("flux1")) return "Flux 1";
        return "";
    }

    // Read and validate a model header, checking for tensor data and LoRA compatibility.
    private static string ReadHeader(string path,bool adapter)
    {
        using var stream=File.OpenRead(path);
        using var reader=new BinaryReader(stream);
        var size=reader.ReadUInt64();
        if(size is 0 or >16777216 || size>=(ulong)stream.Length-8)
            throw new InvalidDataException("Некорректный заголовок или превышен лимит 16 МиБ.");
        using var doc=JsonDocument.Parse(reader.ReadBytes((int)size));
        var meta="";
        var tensors=false;
        var lora=false;
        foreach(var field in doc.RootElement.EnumerateObject())
        {
            if(field.Name=="__metadata__")
            {
                foreach(var prop in field.Value.EnumerateObject())
                    if(prop.Name is "modelspec.architecture" or "ss_base_model_version" or "ss_sd_model_name" or "model")
                        meta+=" "+prop.Value.ToString();
                continue;
            }
            if(!field.Value.TryGetProperty("data_offsets",out var offsets) || offsets.GetArrayLength()!=2 ||
                offsets[0].GetInt64()<0 || offsets[1].GetInt64()<offsets[0].GetInt64() ||
                offsets[1].GetInt64()>stream.Length-8-(long)size)
                throw new InvalidDataException("Ошибка границ тензора.");
            tensors=true;
            lora|=field.Name.Contains("lora",StringComparison.OrdinalIgnoreCase);
        }
        if(!tensors || (adapter && !lora)) throw new InvalidDataException(adapter ? "Не распознаны тензоры LoRA." : "Нет тензоров.");
        return meta;
    }

    // Verify a model file exists, matches expected family, and returns compatibility status.
    public static string Check(string root,string category,string name,string expected,string original)
    {
        var path=GenerationPlan.Folders[category].Select(d=>GenerationPlan.Under(Path.Combine(root,"models",d),name))
            .FirstOrDefault(File.Exists) ?? throw new InvalidDataException("Нет файла · "+name);
        if(!name.EndsWith(".safetensors",StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("Для замены поддерживается Safetensors.");
        var metadata=ReadHeader(path,category=="lora_name");
        var family=Family(metadata);
        if(family=="") family=Family(name);
        if(expected=="Wan 5B")
        {
            if(family=="Wan" && (name+" "+metadata).Contains("14b",StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("Разные варианты Wan · граф 5B, файл 14B.");
            expected="Wan";
        }
        if(category=="vae_name" && family=="" && name.Contains("flux2",StringComparison.OrdinalIgnoreCase))
        {
            if(expected is not ("MOSS" or "Klein")) family="Flux 2";
        }
        if(expected!="" && family!="" && family!=expected)
            throw new InvalidDataException($"Разные семейства · {family} и {expected} · {name}");
        return name==original ? "Из workflow" : family=="" || expected=="" ?
            "Совместимость неизвестна" : $"Семейство совпадает · {family}";
    }

    // Determine expected model family from graph nodes or fallback to a default based on naming.
    public static string Expected(JsonObject graph)
    {
        var slot=Slots(graph).FirstOrDefault(s=>s.Field is "unet_name" or "ckpt_name");
        if(slot?.Original.Contains("wan2.2_ti2v_5B",StringComparison.OrdinalIgnoreCase)==true) return "Wan 5B";
        foreach(var (_,node) in graph)
            if(node?["class_type"]?.ToString()=="CLIPLoader" && node["inputs"]?["type"] is JsonValue t &&
                Family(t.ToString()) is {Length:>0} family) return family;
        return Family(slot?.Original ?? "");
    }

    // Apply selected model replacements to a graph, ensuring LoRA settings and model compatibility.
    internal static string[] Apply(JsonObject graph,string root,GenerationSelection selection)
    {
        if(!selection.Valid()) throw new InvalidDataException("Проверьте выбор моделей и силу LoRA.");
        var expected=Expected(graph);
        var slots=Slots(graph);
        var notes=new List<string>();
        foreach(var (key,name) in selection.Replacements)
        {
            var slot=slots.SingleOrDefault(s=>s.Key==key) ?? throw new InvalidDataException("Узел изменён · "+key+". Сбросьте замены.");
            var id=key[..key.LastIndexOf('/')];
            notes.Add(name+" · "+Check(root,Category(slot.Field),name,expected,slot.Original));
            graph[id]!["inputs"]![slot.Field]=name;
        }
        if(selection.Adapter is not {} adapter) return notes.ToArray();
        notes.Add(adapter+" · "+Check(root,"lora_name",adapter,expected,""));
        var sources=graph.Where(n=>n.Value?["class_type"]?.ToString() is "UNETLoader" or "CheckpointLoaderSimple").ToArray();
        if(sources.Length!=1) throw new InvalidDataException("Для дополнительной LoRA нужен один UNETLoader или CheckpointLoaderSimple.");
        var source=sources[0].Key;
        var idNew="ruun_lora";
        while(graph.ContainsKey(idNew)) idNew+="_";
        var links=0;
        foreach(var (_,node) in graph)
        {
            if(node?["inputs"]?["model"] is not JsonArray link || link.Count!=2 ||
                link[0]?.ToString()!=source || link[1]?.ToString()!="0") continue;
            link[0]=idNew;
            links++;
        }
        if(links==0) throw new InvalidDataException("Нет подключения MODEL для LoRA.");
        graph[idNew]=new JsonObject {["class_type"]="LoraLoaderModelOnly",["inputs"]=new JsonObject {
            ["model"]=new JsonArray(source,0),["lora_name"]=adapter,["strength_model"]=selection.Strength }};
        return notes.ToArray();
    }
}
