// Talk to the local ComfyUI server for validation, submission and results. Distinguish dependency errors,
// interrupted jobs and completed output files.

using System.Net.Http;
using System.Net.Http.Json;
using System.Text.Json.Nodes;

namespace AIControlPanel.Services;

internal sealed partial class StackManager
{
    private static readonly HttpClient GenerationHttp=new(new HttpClientHandler {AllowAutoRedirect=false,UseProxy=false})
    {
        BaseAddress=new Uri("http://127.0.0.1:"+HostConfiguration.ComfyPort+"/"),
        Timeout=TimeSpan.FromSeconds(25), MaxResponseContentBufferSize=32*1024*1024
    };

    // Check if ComfyUI is running and validate dependencies for a generation plan.
    internal async Task<string[]> CheckGenerationAsync(GenerationPlan plan,CancellationToken token)
    {
        var pid=await ProcessTreeController.FindListenerPidAsync(int.Parse(HostConfiguration.ComfyPort),token);
        if(pid==null || !ProcessTreeController.IsExpectedExecutable(pid.Value,HostConfiguration.ComfyPython))
            throw new InvalidOperationException("Узлы не проверены. Запустите ComfyUI из панели и повторите проверку.");
        var info=JsonNode.Parse(await GenerationHttp.GetStringAsync("object_info",token))!.AsObject();
        return MissingDependencies(plan,info);
    }

    // Identify missing model slots and dependencies required for the generation plan.
    internal static string[] MissingDependencies(GenerationPlan plan,JsonObject info)
    {
        var missing=plan.Nodes.Where(n=>!info.ContainsKey(n)).ToList();
        var choices=GenerationModels.Slots(plan.Graph).Concat(
            GenerationParameters.Describe(plan.Graph)
                .Where(p=>p.Field is "sampler_name" or "scheduler")
                .Select(p=>new ModelSlot(p.Id+"/"+p.Field,p.Field,p.Label,p.Original)));
        foreach(var slot in choices)
        {
            var id=slot.Key[..slot.Key.LastIndexOf('/')];
            var type=plan.Graph[id]!["class_type"]!.ToString();
            if(info[type]?["input"] is not JsonObject input) continue;
            var spec=input["required"]?[slot.Field] ?? input["optional"]?[slot.Field];
            if(spec is not JsonArray fields || fields.Count==0) continue;
            var options=fields[0] as JsonArray;
            if(options==null && fields.Count>1 && fields[1] is JsonObject settings)
                options=settings["options"] as JsonArray;
            if(options!=null && !options.Any(v=>v?.ToString()==slot.Original))
                missing.Add($"{type} · сервер не предлагает {slot.Original}");
        }
        return missing.Distinct().ToArray();
    }

    // Validate generation plan and submit to ComfyUI server with error handling.
    internal async Task<string> SubmitGenerationAsync(GenerationPlan plan,CancellationToken token)
    {
        if(plan.Errors.Length>0) throw new InvalidOperationException(string.Join("\n",plan.Errors));
        var missing=await CheckGenerationAsync(plan,token);
        if(missing.Length>0) throw new InvalidOperationException("Не хватает зависимостей · "+string.Join(", ",missing));
        var status=await ReadComfyAsync(token);
        if(!status.Module.IsRunning || status.ActiveQueueCount!=0)
            throw new InvalidOperationException("Нужна подтверждённая пустая очередь ComfyUI.");
        using var response=await GenerationHttp.PostAsJsonAsync("prompt",new {prompt=plan.Graph,client_id=plan.ClientId},token);
        var content=await response.Content.ReadAsStringAsync(token);
        if(!response.IsSuccessStatusCode)
            throw new InvalidOperationException(SubmissionError((int)response.StatusCode,content));
        var body=JsonNode.Parse(content);
        var id=body?["prompt_id"]?.ToString();
        return Guid.TryParse(id,out _) ? id! : throw new InvalidDataException("Сервер не подтвердил номер задания.");
    }

    // Truncate long JSON string values to a concise summary for display.
    private static string Brief(JsonNode? value)
    {
        if(value is not JsonValue) return "";
        var line=value.ToString().Trim().Split(['\r','\n'],2)[0];
        return line.Length>180 ? line[..180]+"…" : line;
    }

    // Generate a descriptive label for a ComfyUI node with optional error reason.
    private static string DescribeNode(string id,JsonObject node,string reason)
    {
        var type=Brief(node["node_type"] ?? node["class_type"]);
        var label=string.Join(" ",new[]{"Узел",id,type}.Where(t=>t.Length>0));
        return reason.Length==0 ? label : label+" · "+reason;
    }

    // Construct a detailed error message from ComfyUI HTTP response and node errors.
    internal static string SubmissionError(int code,string content)
    {
        var prefix=$"ComfyUI · HTTP {code}";
        try
        {
            if(JsonNode.Parse(content) is not JsonObject body) return prefix;
            if(body["node_errors"] is JsonObject nodes)
            foreach(var (id,value) in nodes)
            {
                if(value is not JsonObject node || node["errors"] is not JsonArray errors ||
                    errors.FirstOrDefault() is not JsonObject first) continue;
                var reason=string.Join(" · ",new[]{Brief(first["message"]),Brief(first["details"])}.Where(s=>s.Length>0));
                return prefix+" · "+DescribeNode(id,node,reason);
            }
            var detail=Brief(body["error"] is JsonObject error ? error["message"] : body["error"]);
            return detail.Length>0 ? prefix+" · "+detail : prefix;
        }
        catch(System.Text.Json.JsonException) { return prefix; }
    }

    // Extract and describe execution errors from ComfyUI status with resolution hints.
    internal static string? ExecutionError(JsonNode? status)
    {
        if(status is not JsonObject state) return null;
        if(state["messages"] is JsonArray messages)
        foreach(var item in messages.Reverse())
        {
            if(item is not JsonArray pair || pair.Count<2) continue;
            if(Brief(pair[0])=="execution_interrupted") return "Выполнение прервано в ComfyUI.";
            if(Brief(pair[0])!="execution_error" || pair[1] is not JsonObject error) continue;
            var kind=Brief(error["exception_type"]);
            var message=Brief(error["exception_message"]);
            var reason=string.Join(" · ",new[]{kind,message}.Where(s=>s.Length>0));
            var hint=reason.Contains("OutOfMemory",StringComparison.OrdinalIgnoreCase) ||
                reason.Contains("out of memory",StringComparison.OrdinalIgnoreCase)
                ? " · Уменьшите разрешение или число кадров. Для VAE попробуйте CPU." : "";
            return DescribeNode(Brief(error["node_id"]),error,reason)+hint;
        }
        return Brief(state["status_str"])=="error" ? "Ошибка выполнения. Проверьте историю ComfyUI." : null;
    }

    // Retrieve and validate the output file path for a completed generation task.
    internal static async Task<string?> GenerationResultAsync(string id,CancellationToken token)
    {
        if(!Guid.TryParse(id,out _)) throw new InvalidDataException("Неверный номер задания.");
        var entry=JsonNode.Parse(await GenerationHttp.GetStringAsync("history/"+id,token))?[id];
        if(entry==null) return null;
        if(Interrupted(entry["status"])) throw new JobStoppedException("Выполнение прервано в ComfyUI.");
        if(ExecutionError(entry["status"]) is string error)
            throw new InvalidOperationException(error);
        if(entry["outputs"] is JsonObject outputs)
        foreach(var node in outputs)
        foreach(var field in new[]{"images","videos","gifs"})
        {
            if(node.Value?[field] is not JsonArray list) continue;
            foreach(var file in list)
            {
                if(file?["type"]?.ToString()!="output" || file["subfolder"]?.ToString()!="ruun") continue;
                var path=GenerationPlan.Under(Path.Combine(HostConfiguration.ComfyRoot,"output","ruun"),file["filename"]!.ToString());
                if(File.Exists(path)) return path;
            }
        }
        throw new InvalidOperationException("Задание завершено без доступного файла в output/ruun.");
    }
}
