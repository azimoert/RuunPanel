// Describe generation profiles and build requests from local API workflows. Validate paths and apply
// overrides to a working graph before submission.

using System.Text.Json.Nodes;

namespace AIControlPanel.Services;

internal sealed record GenerationProfile(string Id,string Name,string Workflow)
{
    public Dictionary<string,string> Parameters {get;init;}=new();
    public GenerationSelection Models {get;init;}=new();
}
internal sealed record GenerationCatalog(string ActiveId,GenerationProfile[] Profiles)
{
    public bool GpuVae { get; init; }
    public bool WanImageOffered { get; init; }
    public GenerationProfile Active=>Profiles.Single(p=>p.Id==ActiveId);
    // Create a default generation catalog with predefined profiles and paths.
    public static GenerationCatalog Defaults()
    {
        var root=Path.Combine(PanelPaths.Integrations,"comfyui-mcp")+Path.DirectorySeparatorChar;
        return new("moss",[
            new("moss","MOSS · изображение",root+"workflow.json"),
            new("klein","FLUX Klein · правка",root+"reference-workflow.json"),
            new("wan","Wan 2.2 · из текста",root+"video-workflow.json"),
            new("wan-image","Wan 2.2 · из картинки",root+"wan-fox-api.json")]) { WanImageOffered=true };
    }
    // Check generation profiles and the active selection before using this catalog.
    internal static void Validate(GenerationCatalog data)
    {
        if(data.Profiles==null || data.Profiles.Any(p=>p==null || p.Parameters==null || p.Parameters.Values.Any(string.IsNullOrWhiteSpace) || p.Models==null || !p.Models.Valid() || string.IsNullOrWhiteSpace(p.Id) ||
            string.IsNullOrWhiteSpace(p.Name) || !ModelLibrary.Local(p.Workflow) ||
            !p.Workflow.EndsWith(".json",StringComparison.OrdinalIgnoreCase)) ||
            data.Profiles.Select(p=>p.Id).Distinct().Count()!=data.Profiles.Length ||
            data.Profiles.Select(p=>p.Name.Trim()).Distinct(StringComparer.OrdinalIgnoreCase).Count()!=data.Profiles.Length ||
            !data.Profiles.Any(p=>p.Id==data.ActiveId))
            throw new InvalidDataException("Проверьте активный профиль, уникальность названий и локальный путь к JSON.");
    }
    // Load generation catalog and ensure Wan image profile is included.
    public static GenerationCatalog Load(string path,out string? warning)
    {
        var data=ConfigurationFile.Load<GenerationCatalog>(path,Defaults,Validate,out warning);
        if(data.WanImageOffered) return data;
        var wan=Defaults().Profiles.Single(p=>p.Id=="wan-image");
        var exists=data.Profiles.Any(p=>p.Id==wan.Id ||
            p.Name.Trim().Equals(wan.Name,StringComparison.OrdinalIgnoreCase) ||
            Path.GetFullPath(p.Workflow).Equals(wan.Workflow,StringComparison.OrdinalIgnoreCase));
        return data with { WanImageOffered=true, Profiles=exists ? data.Profiles : [.. data.Profiles,wan] };
    }
    public void Save(string path)=>ConfigurationFile.Save(path,this,Validate);
}

internal sealed record GenerationPlan(JsonObject Graph,string[] Nodes,string[] Files,string[] Errors,bool Reference)
{
    // Normalize and validate a relative path against a root directory.
    internal static string Under(string root,string relative)
    {
        var prefix=Path.TrimEndingDirectorySeparator(Path.GetFullPath(root))+Path.DirectorySeparatorChar;
        if(string.IsNullOrWhiteSpace(relative) || Path.IsPathRooted(relative) || relative.Contains(':') ||
            relative.Split('/','\\').Contains("..")) throw new InvalidDataException("Недопустимый путь в workflow.");
        var path=Path.GetFullPath(relative,prefix);
        if(!path.StartsWith(prefix,StringComparison.OrdinalIgnoreCase)) throw new InvalidDataException("Файл вне каталога.");
        return path;
    }

    internal static readonly Dictionary<string,string[]> Folders=new()
    {
        ["unet_name"]=["diffusion_models","unet"], ["ckpt_name"]=["checkpoints"],
        ["clip_name"]=["text_encoders","clip"], ["vae_name"]=["vae"], ["lora_name"]=["loras"],
        ["control_net_name"]=["controlnet"], ["clip_vision_name"]=["clip_vision"], ["upscale_model"]=["upscale_models"]
    };

    public string[] Notes {get;init;}=[];
    internal string ClientId {get;}=Guid.NewGuid().ToString("N");
    internal int MissingReferenceCount {get;init;}
    public long? WeightBytes {get;init;}
    internal static GenerationPlan Read(string path,string root,string reference,string prompt)=>
        Build(path,root,reference,prompt,new());

    internal static GenerationPlan Build(string path,string root,string reference,string prompt,GenerationSelection selection)=>
        Configure(path,root,reference,prompt,selection,new());

    // Prepare generation plan by applying parameters and models to a graph.
    internal static GenerationPlan Configure(string path,string root,string reference,string prompt,
        GenerationSelection selection,Dictionary<string,string> parameters)
    {
        var graph=ReadGraph(path);
        var notes=GenerationParameters.Apply(graph,parameters).Concat(GenerationModels.Apply(graph,root,selection)).ToArray();
        return Prepare(graph,root,reference,prompt,notes);
    }

    // Read and validate a JSON workflow file from a local path.
    internal static JsonObject ReadGraph(string path)
    {
        if(!ModelLibrary.Local(path) || !path.EndsWith(".json",StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("Укажите локальный JSON в формате API.");
        using var stream=File.OpenRead(path);
        if(stream.Length>4194304) throw new InvalidDataException("Workflow превышает 4 МиБ.");
        return JsonNode.Parse(stream)?.AsObject() ?? throw new InvalidDataException("Пустой workflow.");
    }

    // Analyze a JSON graph to prepare generation plan with file and weight data.
    private static GenerationPlan Prepare(JsonObject graph,string root,string reference,string prompt,string[] notes)
    {
        var files=new List<string>();
        var weights=new Dictionary<string,long>(StringComparer.OrdinalIgnoreCase);
        var errors=new List<string>();
        int missingReferences=0;
        var nodes=new HashSet<string>();
        bool image=false,output=false,text=false;
        foreach(var (id,node) in graph)
        {
            if(node is not JsonObject obj || obj["class_type"]?.GetValue<string>() is not string type ||
                obj["inputs"] is not JsonObject args)
                throw new InvalidDataException("Нужен экспорт ComfyUI в формате API с class_type и inputs.");
            nodes.Add(type);
            foreach(var (key,value) in args.ToArray())
            {
                if(value is JsonArray link && link.Count==2 && link[0] is JsonValue src &&
                    src.TryGetValue<string>(out var source) && link[1] is JsonValue index && index.TryGetValue<int>(out _) &&
                    !graph.ContainsKey(source)) errors.Add($"Узел {id} ссылается на отсутствующий {source}");
                if(value is not JsonValue literal || !literal.TryGetValue<string>(out var name)) continue;
                if(!Folders.TryGetValue(GenerationModels.Category(key),out var dirs)) continue;
                files.Add(dirs[0]+"/"+name);
                var found=dirs.Select(d=>Under(Path.Combine(root,"models",d),name)).FirstOrDefault(File.Exists);
                if(found==null) errors.Add("Нет модели · "+name);
                else weights[found]=new FileInfo(found).Length;
            }
            if(type=="LoadImage")
            {
                image=true;
                if(string.IsNullOrWhiteSpace(reference) || !File.Exists(Under(Path.Combine(root,"input"),reference)))
                    { missingReferences=1; errors.Add("Выберите изображение из папки input."); }
                args["image"]=reference;
            }
            if(type=="CLIPTextEncode" && args["text"] is JsonValue t && t.TryGetValue<string>(out var str) && string.IsNullOrWhiteSpace(str))
            {
                text=true;
                args["text"]=prompt;
            }
            if(type is "SaveImage" or "SaveVideo")
            {
                output=true;
                args["filename_prefix"]="ruun/"+Guid.NewGuid().ToString("N");
            }
        }
        if(!output) errors.Add("Нет SaveImage или SaveVideo.");
        if(!text) errors.Add("Нужно пустое поле text в CLIPTextEncode для запроса.");
        return new(graph,nodes.Order().ToArray(),files.Distinct().ToArray(),errors.Distinct().ToArray(),image) { Notes=notes, MissingReferenceCount=missingReferences, WeightBytes=weights.Count>0 && weights.Count==files.Distinct(StringComparer.OrdinalIgnoreCase).Count() ? weights.Values.Sum() : null };
    }
}
