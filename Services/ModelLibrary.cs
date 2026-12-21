// Index local model files and remember selections by engine. Read GGUF metadata to assess compatibility
// without loading model weights into an engine.

using System.Text;
using System.Text.RegularExpressions;

namespace AIControlPanel.Services;

internal sealed record ModelEntry(string Key,string Name,string Source,string Architecture,string Quant,long Bytes,
    int Context,double KvBytesPerToken,bool Embedding,string? Problem=null,string? Instance=null)
{
    public string Size => Bytes>0 ? $"{Bytes/1073741824d:0.00} GiB" : "Размер неизвестен";
    public string Summary => $"{Source}  ·  {Size}  ·  {Quant}";
    public string Purpose => Embedding ? "Эмбеддинги" : "Текст";
    public string Id => Source+"|"+Key;
    // Estimate memory usage for a model based on context and KV cache.
    public string Estimate(int context)
    {
        if (Embedding || Bytes<=0 || KvBytesPerToken<=0 || context<=0) return "Недостаточно данных для оценки";
        var cache=KvBytesPerToken*context;
        return $"≈ {(Bytes+cache)/1073741824d:0.00} GiB  ·  веса и {cache/1073741824d:0.00} GiB кэша KV (FP16)";
    }
}

internal sealed record ModelChoice(string Key,string Source,int Context,bool Cpu);
internal sealed record ModelLibrary(string[] Folders,Dictionary<string,ModelChoice> Selected,Dictionary<string,string> Tasks)
{
    public static ModelLibrary Defaults() => new([Path.Combine(PanelPaths.Ai,@"Models\LLM"),Path.Combine(PanelPaths.Ai,@"Models\Embeddings")],new(),new());
    // Validate model library data for correct paths, formats, and parameters.
    internal static void Validate(ModelLibrary library)
    {
        if (library.Folders==null || library.Selected==null || library.Tasks==null ||
            library.Folders.Any(f=>!Local(f)) || library.Selected.Values.Any(v=>v==null ||
            string.IsNullOrWhiteSpace(v.Key) || v.Context is <256 or >524288 ||
            v.Source is not ("GGUF" or EngineProfile.Ollama or EngineProfile.Studio) ||
            (v.Source=="GGUF" && !Local(v.Key))))
            throw new InvalidDataException("Проверьте пути и параметры моделей.");
    }
    internal static bool Local(string path) => !string.IsNullOrWhiteSpace(path) && Path.IsPathFullyQualified(path)
        && !path.StartsWith(@"\") && !path.StartsWith("//");
    public static ModelLibrary Load(string path,out string? warning) =>
        ConfigurationFile.Load<ModelLibrary>(path,Defaults,Validate,out warning);
    public void Save(string path) => ConfigurationFile.Save(path,this,Validate);

    // Scan model folders for valid GGUF files and report errors or issues.
    public (List<ModelEntry> Models,List<string> Issues) Scan(CancellationToken token)
    {
        var rows=new List<ModelEntry>();
        var issues=new List<string>();
        var seen=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var options=new EnumerationOptions { RecurseSubdirectories=true, AttributesToSkip=FileAttributes.ReparsePoint,
            MaxRecursionDepth=24,IgnoreInaccessible=true };
        foreach(var folder in Folders)
        {
            if (!Directory.Exists(folder)) { issues.Add("Нет папки · "+folder); continue; }
            try
            {
                foreach(var file in Directory.EnumerateFiles(folder,"*.gguf",options))
                {
                    token.ThrowIfCancellationRequested();
                    var path=Path.GetFullPath(file);
                    if(!seen.Add(path)) continue;
                    try { rows.Add(Gguf.Read(path)); }
                    catch(Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException or OverflowException or ArgumentException)
                    {
                        rows.Add(new(path,Path.GetFileName(path),"GGUF","—","—",0,0,0,false,"Ошибка GGUF · "+ex.Message));
                    }
                }
            }
            catch(Exception ex) when (ex is IOException or UnauthorizedAccessException) { issues.Add(ex.Message); }
        }
        return (rows,issues);
    }
}

// Only parse the bounded metadata section. Skip tokenizer arrays and tensor weights.
internal static class Gguf
{
    private static readonly Dictionary<int,string> Types=new()
    {
        [0]="F32",[1]="F16",[2]="Q4_0",[3]="Q4_1",[7]="Q8_0",[8]="Q5_0",[9]="Q5_1",[10]="Q2_K",
        [11]="Q3_K_S",[12]="Q3_K_M",[13]="Q3_K_L",[14]="Q4_K_S",[15]="Q4_K_M",[16]="Q5_K_S",
        [17]="Q5_K_M",[18]="Q6_K",[32]="BF16"
    };
    // Validate path and load GGUF model data from local file with UTF-8 encoding.
    public static ModelEntry Read(string path)
    {
        if (!ModelLibrary.Local(path) || !path.EndsWith(".gguf",StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("Ожидается локальный GGUF.");
        using var stream=new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.Read,65536);
        using var r=new BinaryReader(stream,Encoding.UTF8);
        if (r.ReadUInt32()!=0x46554747 || r.ReadUInt32() is not (2 or 3)) throw new InvalidDataException("Ожидается GGUF v2/v3.");
        var tensors=r.ReadUInt64();
        var count=r.ReadUInt64();
        if (count>65536 || tensors is 0 or >1000000) throw new InvalidDataException("Неверные размеры заголовка.");
        var limit=Math.Min(stream.Length,128L*1024*1024);
        // Move stream position forward by specified bytes within metadata limits.
        void Skip(ulong bytes)
        {
            if(stream.Position>limit || bytes>(ulong)(limit-stream.Position)) throw new InvalidDataException("Превышена граница метаданных.");
            stream.Position+=(long)bytes;
        }
        // Read UTF-8 encoded string from GGUF file with length validation.
        string Text()
        {
            var n=r.ReadUInt64();
            if(n>65536) throw new InvalidDataException("Слишком длинная строка GGUF.");
            return Encoding.UTF8.GetString(r.ReadBytes((int)n));
        }
        var numbers=new Dictionary<string,int>();
        var texts=new Dictionary<string,string>();
        int[] widths=[1,1,2,2,4,4,4,1,0,0,8,8,8];
        long remaining=4_000_000;
        for(ulong i=0;i<count;i++)
        {
            Skip(0);
            var key=Text();
            var type=r.ReadUInt32();
            if (type==9)
            {
                var sub=r.ReadUInt32();
                var length=r.ReadUInt64();
                if (sub>=widths.Length || sub==9 || length>(ulong)remaining) throw new InvalidDataException("Недопустимый массив GGUF.");
                remaining-=(long)length;
                if (sub==8) { for(ulong j=0;j<length;j++) Skip(r.ReadUInt64()); }
                else Skip(length*(ulong)widths[sub]);
            }
            else if (type==8)
            {
                if (key is "general.name" or "general.architecture" or "general.type") texts[key]=Text();
                else Skip(r.ReadUInt64());
            }
            else if (type is 4 or 5) numbers[key]=r.ReadInt32();
            else if (type==2) numbers[key]=r.ReadUInt16();
            else if (type<widths.Length) Skip((ulong)widths[type]);
            else throw new InvalidDataException("Неизвестный тип GGUF.");
        }
        Skip(0);
        if(stream.Length-stream.Position<(long)tensors*24) throw new InvalidDataException("Файл обрезан.");
        var arch=texts.GetValueOrDefault("general.architecture") ?? throw new InvalidDataException("Нет архитектуры.");
        int N(string suffix) => numbers.GetValueOrDefault(arch+"."+suffix);
        var stem=Path.GetFileNameWithoutExtension(path);
        var embedding=arch is "bert" or "nomic-bert" or "xlmr" or "t5encoder" ||
            Regex.IsMatch(stem,@"(?i)(^bge-|embed|rerank)");
        var quant=Types.GetValueOrDefault(numbers.GetValueOrDefault("general.file_type",-1)) ??
            Regex.Match(stem,@"(?i)(?:I?Q\d[\w_]*|BF16|F16|F32)").Value;
        var head=N("attention.head_count");
        var dim=head>0 ? N("embedding_length")/head : 0;
        var kv=N("attention.head_count_kv");
        var k=N("attention.key_length");
        var v=N("attention.value_length");
        double cache=2d*N("block_count")*(kv>0 ? kv : head)*((double)(k>0 ? k : dim)+(v>0 ? v : dim));
        string? issue=numbers.GetValueOrDefault("split.count")>1 ? "Разделённый GGUF. Прямой запуск не поддерживается." :
            texts.GetValueOrDefault("general.type","model")!="model" || stem.Contains("mmproj",StringComparison.OrdinalIgnoreCase) ?
            "Вспомогательный файл. Не загружается как отдельная модель." : null;
        return new(path,texts.GetValueOrDefault("general.name",stem),"GGUF",arch,quant=="" ? "—" : quant,
            stream.Length,N("context_length"),cache,embedding,issue);
    }
}
