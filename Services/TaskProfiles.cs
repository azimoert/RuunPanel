// Represent reusable combinations of profiles and their previous selections. Validate references before
// applying or importing a task across configuration files.

using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace AIControlPanel.Services;

internal sealed record TaskProfile(string Shell,string Engine,ModelChoice? Model,string Generation,bool GpuVae)
{
    internal static string Ref(string value) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(value)));
    private static string ModelRef(ModelChoice c)=>Ref(c.Source+"|"+(c.Source=="GGUF" ? Path.GetFileName(c.Key) : c.Key));
    internal string Export() => JsonSerializer.Serialize(new Portable(1,Ref(Shell),Ref(Engine),
        Model==null ? null : ModelRef(Model),Model?.Context,Model?.Cpu,Ref(Generation),GpuVae),
        new JsonSerializerOptions {WriteIndented=true});

    private sealed record Portable(int Version,string Shell,string Engine,string? Model,int? Context,bool? Cpu,string Generation,bool GpuVae);
    // Import a task profile from JSON, validating size, format, and version before creating and selecting it.
    internal static TaskProfile Import(string json,TaskState state,IEnumerable<ModelChoice> known)
    {
        if(json.Length>4096) throw new InvalidDataException("Слишком большой профиль.");
        var data=JsonSerializer.Deserialize<Portable>(json,new JsonSerializerOptions {
            UnmappedMemberHandling=JsonUnmappedMemberHandling.Disallow, RespectRequiredConstructorParameters=true
        });
        if(data?.Version!=1) throw new InvalidDataException("Неизвестный формат профиля.");
        string Resolve(IEnumerable<string> ids,string key)=>ids.SingleOrDefault(x=>Ref(x)==key)
            ?? throw new InvalidDataException("Нет связанного профиля. Сначала добавьте его в панели.");
        var engine=Resolve(state.Engines.Profiles.Select(x=>x.Id),data.Engine);
        ModelChoice? choice=null;
        if(data.Model!=null)
        {
            var matches=known.Where(x=>ModelRef(x)==data.Model)
                .DistinctBy(x=>(x.Source,x.Key)).ToArray();
            if(matches.Length!=1 || data.Context==null || data.Cpu==null)
                throw new InvalidDataException("Выберите однозначную модель в разделе «Модели» и повторите импорт.");
            choice=matches[0] with {Context=data.Context.Value,Cpu=data.Cpu.Value};
        }
        else if(data.Context!=null || data.Cpu!=null) throw new InvalidDataException("Не указана модель.");
        var result=new TaskProfile(Resolve(state.Shells.Profiles.Select(x=>x.Id),data.Shell),engine,choice,
            Resolve(state.Generation.Profiles.Select(x=>x.Id),data.Generation),data.GpuVae);
        state.Select(result);
        return result;
    }
}

internal sealed record TaskUndo(TaskProfile Previous,string ChangedEngine,ModelChoice? PreviousModel);
internal sealed record TaskBook(Dictionary<string,TaskProfile> Slots,TaskUndo? Undo)
{
    public static readonly string[] Names=["Чат","Код","Документы","Графика","Видео","Экономичный"];
    // Validate task book structure, ensuring slots and undo data are correctly formatted and contain valid
    // profiles.
    internal static void Validate(TaskBook b)
    {
        if(b.Slots==null || b.Slots.Keys.Any(k=>!Names.Contains(k)) ||
           b.Undo!=null && (b.Undo.Previous==null || string.IsNullOrWhiteSpace(b.Undo.ChangedEngine)))
            throw new InvalidDataException("Повреждён список задач.");
        foreach(var p in b.Slots.Values.Concat(b.Undo==null ? [] : new[]{b.Undo.Previous}))
            if(p==null || string.IsNullOrWhiteSpace(p.Shell) || string.IsNullOrWhiteSpace(p.Engine) ||
               string.IsNullOrWhiteSpace(p.Generation) || p.Model!=null && string.IsNullOrWhiteSpace(p.Model.Key))
                throw new InvalidDataException("Повреждён профиль задачи.");
    }
    public static TaskBook Load(string path,out string? warning)=>ConfigurationFile.Load<TaskBook>(path,()=>new(new(),null),Validate,out warning);
    public void Save(string path)=>ConfigurationFile.Save(path,this,Validate);
}

internal sealed record TaskState(ShellCatalog Shells,EngineCatalog Engines,ModelLibrary Library,GenerationCatalog Generation)
{
    internal TaskProfile Current=>new(Shells.ActiveId,Engines.ActiveId,Library.Selected.GetValueOrDefault(Engines.ActiveId),Generation.ActiveId,Generation.GpuVae);
    internal TaskUndo Snapshot(string engine)=>new(Current,engine,Library.Selected.GetValueOrDefault(engine));
    // Select a task profile, checking if related profiles exist and updating the active state with the
    // selected profile.
    internal TaskState Select(TaskProfile p,TaskUndo? undo=null)
    {
        var shell=Shells.Profiles.SingleOrDefault(x=>x.Id==p.Shell);
        var engine=Engines.Profiles.SingleOrDefault(x=>x.Id==p.Engine);
        if(shell==null || engine==null || !Generation.Profiles.Any(x=>x.Id==p.Generation))
            throw new InvalidDataException("Связанный профиль удалён. Сохраните задачу заново.");
        var selected=new Dictionary<string,ModelChoice>(Library.Selected);
        // Set a model for an engine, validating compatibility with the engine type, context size, and local
        // availability.
        void Set(string id,ModelChoice? model)
        {
            var e=Engines.Profiles.SingleOrDefault(x=>x.Id==id) ?? throw new InvalidDataException("Движок удалён.");
            if(model==null) {selected.Remove(id);return;}
            if(model.Source!=(e.Kind==EngineProfile.Kobold ? "GGUF" : e.Kind) || model.Context is <256 or >524288 ||
               string.IsNullOrWhiteSpace(model.Key) || model.Source=="GGUF" && !ModelLibrary.Local(model.Key))
                throw new InvalidDataException("Проверьте совместимость движка, модели и контекста.");
            selected[id]=model;
        }
        if(undo!=null) Set(undo.ChangedEngine,undo.PreviousModel);
        Set(p.Engine,p.Model);
        return new(Shells with {ActiveId=p.Shell},Engines with {ActiveId=p.Engine},
            Library with {Selected=selected},Generation with {ActiveId=p.Generation,GpuVae=p.GpuVae});
    }

    // Commit task state changes to disk, writing updated files and rolling back on failure with error
    // handling.
    internal void Commit(string dir,TaskState next,TaskBook book)
    {
        var rollback=new Stack<Action>();
        // Write a file to disk, saving the current state and adding a rollback action to restore it.
        void Write(string file,Action<string> save,Action<string> restore)
        {
            string path=Path.Combine(dir,file);
            save(path);
            rollback.Push(()=>restore(path));
        }
        try
        {
            if(Shells.ActiveId!=next.Shells.ActiveId) Write("shells.json",next.Shells.Save,Shells.Save);
            if(Engines.ActiveId!=next.Engines.ActiveId) Write("engines.json",next.Engines.Save,Engines.Save);
            if(!Library.Selected.OrderBy(x=>x.Key).SequenceEqual(next.Library.Selected.OrderBy(x=>x.Key)))
                Write("models.json",next.Library.Save,Library.Save);
            if(Generation!=next.Generation) Write("generation.json",next.Generation.Save,Generation.Save);
            book.Save(Path.Combine(dir,"tasks.json"));
        }
        catch(Exception ex)
        {
            var errors=new List<Exception>{ex};
            foreach(var revert in rollback) try { revert(); } catch(Exception failure) { errors.Add(failure); }
            if(errors.Count>1) throw new AggregateException("Не удалось полностью вернуть настройки. Проверьте копии .bak.",errors);
            throw;
        }
    }
}
