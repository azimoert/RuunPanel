// Translate a model choice into engine-specific arguments or API requests. Verify model state before
// reporting the outcome of a load or unload.

using System.Net.Http;
using System.Net.Http.Json;
using System.Text.Json;
using AIControlPanel.Models;

namespace AIControlPanel.Services;

internal sealed partial class StackManager
{
    public ModelChoice? Preferred { get; set; }
    private static readonly HttpClient ModelHttp = new(new HttpClientHandler { AllowAutoRedirect=false, UseProxy=false })
        { Timeout=TimeSpan.FromMinutes(3), MaxResponseContentBufferSize=1024*1024 };

    // Generate command-line arguments for GGUF model with engine and model compatibility checks.
    internal static string[] DirectArguments(EngineProfile engine,ModelChoice choice)
    {
        if (engine.Kind!=EngineProfile.Kobold || choice.Source!="GGUF") throw new InvalidOperationException("Смените модель для этого движка.");
        var row=Gguf.Read(choice.Key);
        if (row.Embedding || row.Problem!=null) throw new InvalidOperationException(row.Problem ?? "Модель эмбеддингов не предназначена для чата.");
        if (choice.Context is <256 or >524288 || (row.Context>0 && choice.Context>row.Context))
            throw new InvalidOperationException("Контекст выходит за пределы модели.");
        string[] device=choice.Cpu ? ["--usecpu"] : ["--gpulayers","-1"];
        return ["--model",row.Key,"--contextsize",choice.Context.ToString(),"--skiplauncher","--quiet",
            "--host","127.0.0.1","--port",engine.Port.ToString(),..device];
    }

    // Parse JSON model catalog into list of ModelEntry objects with metadata extraction.
    internal static List<ModelEntry> ParseCatalog(string kind,string json,string? running)
    {
        using var doc=JsonDocument.Parse(json);
        var result=new List<ModelEntry>();
        var ollama=kind==EngineProfile.Ollama;
        var active=ollama ? LoadedModels(kind,running ?? throw new InvalidDataException()) : [];
        static string Str(JsonElement obj,string key) =>
            obj.ValueKind==JsonValueKind.Object && obj.TryGetProperty(key,out var value) ? value.ToString() : "";
        foreach (var m in doc.RootElement.GetProperty("models").EnumerateArray())
        {
            var key=Str(m,ollama ? "name" : "key");
            if (string.IsNullOrWhiteSpace(key)) continue;
            m.TryGetProperty("details",out var details);
            var arch=ollama ? Str(details,"family") : Str(m,"architecture");
            var quant=Str(details,"quantization_level");
            if (!ollama && m.TryGetProperty("quantization",out var q)) quant=Str(q,"name");
            long.TryParse(Str(m,ollama ? "size" : "size_bytes"),out var bytes);
            int.TryParse(Str(m,"max_context_length"),out var context);
            var embedding=ollama ? key.Contains("embed",StringComparison.OrdinalIgnoreCase) || arch.Contains("bert") : Str(m,"type")!="llm";
            string? instance=active.Contains(key) ? key : null;
            if (!ollama && m.TryGetProperty("loaded_instances",out var instances) && instances.GetArrayLength()>0)
                instance=Str(instances[0],"id");
            result.Add(new(key,key,kind,arch==""?"—":arch,quant==""?"—":quant,bytes,context,0,embedding,null,instance));
        }
        return result;
    }
    // Fetch and parse list of models from running server with engine-specific API calls.
    internal async Task<List<ModelEntry>> ServerModelsAsync(CancellationToken token)
    {
        var p=Engine;
        if (p.Kind==EngineProfile.Kobold || !Listening(p.Port)) return [];
        var ollama=p.Kind==EngineProfile.Ollama;
        var list=await EngineHttp.GetStringAsync(p.BaseUrl+(ollama ? "/api/tags" : p.ApiPath),token);
        var running=ollama ? await EngineHttp.GetStringAsync(p.BaseUrl+p.ApiPath,token) : null;
        return ParseCatalog(p.Kind,list,running);
    }

    // Generate API path and payload for model load or unload based on source and state.
    internal static (string Path,object Payload) ModelRequest(ModelEntry row,bool load)
    {
        if (row.Source==EngineProfile.Ollama)
            return ("/api/generate",new {model=row.Key,stream=false,keep_alive=load ? "5m" : "0s"});
        if (row.Source!=EngineProfile.Studio) throw new InvalidOperationException("Неизвестный сервер.");
        if (load) return ("/api/v1/models/load",new {model=row.Key});
        if (string.IsNullOrEmpty(row.Instance)) throw new InvalidOperationException("Нет идентификатора экземпляра.");
        return ("/api/v1/models/unload",new {instance_id=row.Instance});
    }

    internal TimeSpan? ConfirmedLoadTime {get;private set;}
    // Change model state on server with validation of model ownership and confirmation.
    private async Task<string> ChangeServerModelAsync(ModelChoice choice,bool load,CancellationToken token)
    {
        var p=Engine;
        if (choice.Source!=p.Kind) throw new InvalidOperationException("Модель принадлежит другому движку.");
        var item=(await ServerModelsAsync(token)).FirstOrDefault(m=>m.Key==choice.Key)
            ?? throw new InvalidOperationException("Нет модели в локальном списке сервера. Проверьте каталог.");
        if (item.Embedding) throw new InvalidOperationException("Выберите языковую модель.");
        if (load==(item.Instance!=null)) return load ? "Модель уже загружена." : "Модель уже выгружена.";
        var request=ModelRequest(item,load);
        var started=System.Diagnostics.Stopwatch.GetTimestamp();
        using var response=await ModelHttp.PostAsJsonAsync(p.BaseUrl+request.Path,request.Payload,token);
        response.EnsureSuccessStatusCode();
        for(var i=0;i<12;i++)
        {
            var current=(await ServerModelsAsync(token)).FirstOrDefault(m=>m.Key==choice.Key);
            if (current!=null && (load ? current.Instance!=null : current.Instance!=item.Instance))
            {
                if(load) ConfirmedLoadTime=System.Diagnostics.Stopwatch.GetElapsedTime(started);
                return (load ? "Загрузка подтверждена · " : "Экземпляр выгружен · ")+item.Name;
            }
            await Task.Delay(500,token);
        }
        throw new InvalidOperationException("Сервер не подтвердил изменение состояния. Обновите список.");
    }

    // Change model state on Kobold or server with load confirmation and timeout handling.
    internal async Task<string> ChangeModelAsync(ModelChoice choice,bool load,CancellationToken token)
    {
        var p=Engine;
        ConfirmedLoadTime=null;
        if (p.Kind!=EngineProfile.Kobold) return await ChangeServerModelAsync(choice,load,token);
        if (!load) return await StopEngineAsync(token);
        if (Listening(p.Port) || ProcessTreeController.IsExecutableRunning(p.Location))
            throw new InvalidOperationException("Сначала выгрузите текущую модель KoboldCpp.");
        var old=Preferred;
        try
        {
            Preferred=choice;
            var started=System.Diagnostics.Stopwatch.GetTimestamp();
            await StartEngineAsync(token);
            for(var i=0;i<120;i++)
            {
                await Task.Delay(1000,token);
                if (!Listening(p.Port)) continue;
                var state=await ReadEngineAsync(token);
                if (state.Health==ModuleHealth.Online)
                {
                    ConfirmedLoadTime=System.Diagnostics.Stopwatch.GetElapsedTime(started);
                    return "API подтвердил загрузку · "+state.Detail;
                }
            }
            throw new InvalidOperationException("Через 120 секунд API не подтвердил загрузку. Проверьте журнал и состояние процесса.");
        }
        finally { Preferred=old; }
    }
}
