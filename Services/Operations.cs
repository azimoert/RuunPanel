// Exercise tracking and cancellation of queued work. Use controlled operations to make state changes
// observable.

using System.Net;
using System.Net.Http;
using System.Net.WebSockets;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace AIControlPanel.Services;

internal sealed class JobStoppedException(string message):OperationCanceledException(message);

internal sealed class Operation(string title,string query)
{
    public (string Prompt,string Reference)? EditorInput {get;set;}
    public Guid LocalId {get;init;}=Guid.NewGuid();
    public string? Checkpoint {get;set;}
    public string Title {get;}=title;
    public string Query {get;}=query;
    public DateTime Created {get;init;}=DateTime.UtcNow;
    public DateTime? Started {get;set;}
    public DateTime? Finished {get;set;}
    public string? ServerId {get;set;}
    public string? File {get;set;}
    public string State {get;set;}="В очереди";
    public string Detail {get;set;}="";
    public double? Progress {get;set;}
    public bool Cancelling {get;set;}
    public bool Dispatched {get;set;}
    public bool RemovedPending {get;set;}
    public bool Local {get;init;}=true;
    public GenerationJob? Request {get;set;}
    public string Group=>State switch {
        "В очереди"=>"Очередь","Готово"=>"Готовые","Отменено"=>"Отменённые",
        _ when Finished==null && Local=>"В работе",_=>"Ошибки и прочее"};
    public string Caption=>$"{Created.ToLocalTime():dd.MM HH:mm:ss}   ·   {State}";
    public string Duration=>!Local && Finished==null ? "—" :
        ((Finished??DateTime.UtcNow)-Created).ToString(@"hh\:mm\:ss");
    public bool Matches(string filter,string search)=>(filter=="Все" || Group==filter) &&
        UiLanguage.Matches($"{Title} {State} {Query} {ServerId} {File}",search);
}

internal sealed class OperationQueue
{
    private readonly Queue<Operation> waiting=new();
    public IEnumerable<Operation> Waiting=>waiting;
    public Operation? Current {get;private set;}
    public bool Paused {get;private set;}
    public bool Busy=>Current!=null || waiting.Count>0;
    // Enqueue generation job with validation and copy to avoid reference issues.
    public Operation Enqueue(GenerationJob job)
    {
        if(waiting.Count>=20) throw new InvalidOperationException("В очереди уже 20 заданий.");
        var copy=JsonSerializer.Deserialize<GenerationJob>(JsonSerializer.Serialize(job))!;
        var op=new Operation(copy.Profile.Name,copy.Prompt){Request=copy};
        waiting.Enqueue(op);
        return op;
    }
    // A restored queue stays inert until the user explicitly resumes it.
    public Operation[] Restore(GenerationDraft draft,string path)
    {
        if(Busy) throw new InvalidOperationException("Сначала завершите текущую очередь.");
        var items=draft.Waiting.Select(j=>new Operation(j.Request.Profile.Name,j.Request.Prompt)
            {LocalId=j.Key,Checkpoint=path,Request=j.Request,Created=j.Request.Created}).ToArray();
        foreach(var item in items) waiting.Enqueue(item);
        Paused=items.Length>0;
        return items;
    }
    // Start next queued operation after checkpoint claim and state update.
    public Operation? Start()
    {
        if(Paused || Current!=null || !waiting.TryPeek(out var op)) return null;
        if(op.Checkpoint is {} path)
        {
            try { GenerationDraft.Claim(path,op.LocalId); }
            catch(Exception ex) { Pause("Отправка остановлена · "+ex.Message); return null; }
        }
        waiting.Dequeue();
        op.Started=DateTime.UtcNow;
        op.State="Проверка";
        return Current=op;
    }
    // Mark operation as complete and update paused status based on queue state.
    public void Complete(Operation op)
    {
        if(Current!=op) throw new InvalidOperationException("Задание сменилось.");
        Current=null;
        op.Finished=DateTime.UtcNow;
        op.Request=null;
        Paused=waiting.Count>0 && op.State!="Готово";
    }
    // Pause queue with specified reason and update first job detail.
    public void Pause(string reason)
    {
        if(!waiting.TryPeek(out var head)) return;
        Paused=true;
        head.Detail=reason;
    }
    // Continue previously paused work.
    public void Resume()=>Paused=false;
    // Remove operation from queue, clean checkpoint, and mark as canceled.
    public bool Remove(Operation op)
    {
        if(!waiting.Contains(op)) return false;
        if(op.Checkpoint is {} path && File.Exists(path))
        {
            try { GenerationDraft.Claim(path,op.LocalId,true); }
            catch(Exception ex) { op.Detail="Не удалось обновить копию · "+ex.Message; return false; }
        }
        int count=waiting.Count;
        for(int i=0;i<count;i++)
        {
            var next=waiting.Dequeue();
            if(next!=op) waiting.Enqueue(next);
        }
        op.State="Отменено";
        op.Detail="Снято до отправки в ComfyUI.";
        op.Finished=DateTime.UtcNow;
        op.Request=null;
        if(waiting.Count==0) Paused=false;
        return true;
    }
}

internal sealed partial class StackManager
{
    // Accept only job identifiers that can safely form a single route segment.
    internal static string JobRoute(string id)=>Guid.TryParseExact(id,"D",out _) || Guid.TryParseExact(id,"N",out _)
        ? "api/jobs/"+id : throw new InvalidDataException("Некорректный ID задания.");

    // Fetch job status from server or return null if not found or invalid.
    private static async Task<string?> JobStatus(string id,CancellationToken token)
    {
        using var r=await GenerationHttp.GetAsync(JobRoute(id),token);
        if(r.StatusCode==HttpStatusCode.NotFound) return null;
        r.EnsureSuccessStatusCode();
        var job=JsonNode.Parse(await r.Content.ReadAsStringAsync(token));
        if(job?["id"]?.ToString()!=id) throw new InvalidDataException("ComfyUI не подтвердил ID.");
        return job["status"]?.ToString();
    }

    // Cancel only the current local job after confirming its server process and remote status.
    internal static async Task CancelJobAsync(OperationQueue queue,Operation op,CancellationToken token)
    {
        if(queue.Current!=op || !op.Local || op.Finished!=null || op.ServerId==null || op.Dispatched)
            throw new InvalidOperationException("Можно отменить только своё текущее задание.");
        var id=op.ServerId;
        JobRoute(id);
        var pid=await ProcessTreeController.FindListenerPidAsync(int.Parse(HostConfiguration.ComfyPort),token);
        if(pid==null || !ProcessTreeController.IsExpectedExecutable(pid.Value,HostConfiguration.ComfyPython))
            throw new InvalidOperationException("Не подтверждён процесс ComfyUI.");
        var status=await JobStatus(id,token);
        if(status is not ("pending" or "in_progress") || op.Finished!=null ||
            await ProcessTreeController.FindListenerPidAsync(int.Parse(HostConfiguration.ComfyPort),token)!=pid)
            throw new InvalidOperationException("Активное задание не подтверждено. Команда не отправлена.");
        // Recheck ownership after the status request so a newer job cannot be cancelled.
        if(queue.Current!=op || op.ServerId!=id) throw new InvalidOperationException("Задание сменилось.");
        using var reply=await GenerationHttp.PostAsync(JobRoute(id)+"/cancel",null,token);
        reply.EnsureSuccessStatusCode();
        if(JsonNode.Parse(await reply.Content.ReadAsStringAsync(token))?["cancelled"]?.GetValue<bool>()!=true)
            throw new InvalidOperationException("Сервер не подтвердил команду отмены.");
        op.Dispatched=true;
        if(status=="pending") op.RemovedPending=await JobStatus(id,token)==null;
    }

    internal static bool Interrupted(JsonNode? status)=>status?["messages"] is JsonArray messages &&
        messages.Any(x=>x is JsonArray pair && pair.Count>0 && pair[0]?.ToString()=="execution_interrupted");

    // Update operation progress if the JSON message matches expected format and state.
    internal static bool ReadProgress(Operation op,string json)
    {
        var msg=JsonNode.Parse(json);
        if(msg?["type"]?.ToString()!="progress" || msg["data"] is not JsonObject d ||
           op.ServerId==null || d["prompt_id"]?.ToString()!=op.ServerId || op.Finished!=null || op.State!="В ComfyUI" ||
           d["max"] is not JsonValue max || !max.TryGetValue<int>(out var count) || count<=0 ||
           d["value"] is not JsonValue value || !value.TryGetValue<int>(out var step) || step<0 || step>count) return false;
        op.Progress=100d*step/count;
        op.Detail=$"Текущий узел {d["node"]} · шаг {step} из {count}";
        return true;
    }

    // Listen for WebSocket progress updates from ComfyUI until cancellation or error.
    internal static async Task WatchProgressAsync(Operation op,string client,CancellationToken token)
    {
        try
        {
            using var socket=new ClientWebSocket();
            socket.Options.Proxy=null;
            await socket.ConnectAsync(new Uri($"ws://127.0.0.1:{HostConfiguration.ComfyPort}/ws?clientId={client}"),token);
            var buffer=new byte[65536];
            while(!token.IsCancellationRequested)
            {
                var chunk=await socket.ReceiveAsync(new ArraySegment<byte>(buffer),token);
                if(chunk.MessageType==WebSocketMessageType.Close) break;
                if(chunk.MessageType==WebSocketMessageType.Text && chunk.EndOfMessage)
                    ReadProgress(op,System.Text.Encoding.UTF8.GetString(buffer,0,chunk.Count));
                while(!chunk.EndOfMessage) chunk=await socket.ReceiveAsync(new ArraySegment<byte>(buffer),token);
            }
        }
        catch(Exception ex) when(ex is WebSocketException or OperationCanceledException or JsonException or InvalidOperationException or IOException)
        { /* HTTP history remains authoritative. */ }
    }
}
