// Stack previews and commands share ordered targets. No command is issued during inspection.
using System.Text.Json;

namespace AIControlPanel.Services;

internal sealed record StackStep(string Id,string Name,string[] Targets,string Detail,int Queue=0)
{
    public string? QueueIds {get;init;}
    public bool Changes=>Targets.Length>0;
    public string Caption=>Name+(Targets.Length==0 || Targets[0]==Id ? "" : " · "+string.Join(" → ",Targets));
}

internal sealed record StackPlan(bool Start,StackStep[] Steps,string[] Issues)
{
    public bool Allowed=>Issues.Length==0 && Steps.Any(s=>s.Changes);
    // Generate a plan description with steps, issues, and details for user review.
    public string Describe()
    {
        var lines=new List<string>();
        if(Issues.Length>0) lines.Add("Сначала исправьте\n"+string.Join("\n",Issues.Select(x=>"• "+x))+"\n");
        lines.Add(Start?"Порядок запуска":"Порядок остановки");
        var changes=Steps.Where(s=>s.Changes).ToArray();
        if(changes.Length==0) lines.Add(Issues.Length>0?"Нет подтверждённых действий.":"Изменений не требуется.");
        lines.AddRange(changes.Select((s,i)=>$"{i+1}. {s.Caption}"));
        var details=Steps.Where(s=>s.Detail.Length>0).Select(s=>s.Name+" · "+s.Detail).ToArray();
        if(details.Length>0) lines.Add("\nСейчас\n"+string.Join("\n",details));
        if(!Start) lines.Add("\nn8n и распознавание речи отдельно не останавливаются. Данные и контейнеры сохраняются.");
        return string.Join("\n",lines);
    }

    // Reject stale approval, including new queue activity or a changed container subset.
    public void Verify(StackPlan fresh)
    {
        if(!Allowed || !fresh.Allowed || Start!=fresh.Start || Steps.Length!=fresh.Steps.Length ||
            Steps.Zip(fresh.Steps).Any(x=>x.First.Id!=x.Second.Id || x.First.Name!=x.Second.Name ||
                x.First.Queue!=x.Second.Queue || x.First.QueueIds!=x.Second.QueueIds || !x.First.Targets.SequenceEqual(x.Second.Targets)))
            throw new InvalidOperationException("Состояние изменилось. Откройте план заново. "+string.Join(" ",fresh.Issues));
    }

    // Execute approved changes in order and report how far the plan progressed.
    public async Task<string> RunAsync(Func<StackStep,Task> execute,Action<string> progress)
    {
        if(!Allowed) throw new InvalidOperationException("Нет разрешённого плана.");
        var done=new List<string>();
        // Skip unchanged services and let cancellation propagate to the caller.
        foreach(var step in Steps.Where(s=>s.Changes))
        {
            progress("Выполняется · "+step.Caption);
            try { await execute(step); }
            catch(Exception ex) when(ex is not OperationCanceledException)
            {
                throw new InvalidOperationException($"Завершённые шаги · {(done.Count==0?"нет":string.Join(", ",done))}\nСбой · {step.Caption} · {ex.Message}\nПроверьте состояние и откройте новый план. Автоматического отката нет.",ex);
            }
            done.Add(step.Caption);
            progress("Команда выполнена · "+step.Caption);
        }
        return "Выполнены команды · "+string.Join(", ",done)+(Start?". Готовность API проверяется отдельно.":".");
    }
}

internal sealed partial class StackManager
{
    // Order stack actions according to their dependencies.
    internal string[] StackOrder(bool start)=>start
        ? new[]{"omniroute","comfyui"}.Concat(Engine.Dependencies).Append("engine").Concat(ShellSteps(true)).Append("shell").Distinct().ToArray()
        : ["shell","engine","comfyui","omniroute"];

    // Dispatch compose command to specific group handler based on ID, throw if unknown.
    private Task<CommandResult> StackComposeAsync(string id,string[] args,CancellationToken token)=>id switch
    {
        "omniroute"=>RunOmniRouteComposeAsync(args,token),
        "n8n"=>N8nComposeAsync(args,token),
        "stt-local"=>RunComposeAsync(args,token),
        "shell"=>ProfileComposeAsync(args,token),
        _=>throw new InvalidOperationException("Неизвестная группа.")
    };

    // Create group configuration based on ID, use predefined services or profile data.
    private ShellGroup StackGroup(string id)=>id switch
    {
        "shell"=>Profile.Group,
        "omniroute"=>new(id,"OmniRoute",["redis","omniroute"]),
        _=>new(id,ShellProfile.Shared[id],[id])
    };

    // Check container status for a group, return service states from Docker output.
    private async Task<Dictionary<string,string>> StackStatesAsync(string id,CancellationToken token)
    {
        var ps=await StackComposeAsync(id,["ps","--all","--format","json"],token);
        EnsureCommandSucceeded(ps,"Проверка контейнеров");
        return ParseJsonRecords(ps.StandardOutput,strict:true).ToDictionary(
            x=>x.GetProperty("Service").GetString()!,x=>x.GetProperty("State").GetString()??"unknown");
    }

    // Inspect group configuration and states, return step for execution or inspection.
    private async Task<StackStep> InspectGroupAsync(string id,bool start,Action<int,string,bool> port,CancellationToken token)
    {
        var config=await StackComposeAsync(id,["config","--format","json"],token);
        if(!config.Succeeded) throw new InvalidOperationException("Проверьте Compose · "+Diagnostics.Docker(config.StandardError));
        var states=await StackStatesAsync(id,token);
        return GroupStep(id,start,config.StandardOutput,states,port);
    }

    // Generate step details for group, map services to ports and check for conflicts.
    private StackStep GroupStep(string id,bool start,string json,Dictionary<string,string> states,Action<int,string,bool> port)
    {
        var group=StackGroup(id);
        var targets=group.Plan(start,json,states);
        // Inspect only published TCP ports. Never display resolved Compose secrets.
        using var doc=JsonDocument.Parse(json);
        foreach(var name in group.Services)
        {
            var service=doc.RootElement.GetProperty("services").GetProperty(name);
            if(!service.TryGetProperty("ports",out var ports)) continue;
            foreach(var item in ports.EnumerateArray())
                if(GetString(item,"protocol")!="udp" && int.TryParse(GetString(item,"published"),out var number) && number>0)
                    port(number,group.Name+"/"+name,targets.Contains(name));
        }
        var unchanged=group.Services.Except(targets).ToArray();
        return new(id,group.Name,targets,unchanged.Length==0?"":(start?"уже работают · ":"не запущены · ")+string.Join(", ",unchanged));
    }

    // Build a plan from current service state and flag conflicting ports before confirmation.
    internal async Task<StackPlan> PlanStackAsync(bool start,CancellationToken token)
    {
        var steps=new List<StackStep>();
        var errors=new List<string>();
        var ports=new Dictionary<int,string>();
        // Check port conflicts and if service is listening, add to error list.
        void Port(int number,string name,bool check)
        {
            if(!start) return;
            if(ports.TryGetValue(number,out var other) && other!=name)
                errors.Add($"Порт {number} · {other} и {name}");
            else ports[number]=name;
            if(check && Listening(number)) errors.Add($"{name} · порт {number} занят.");
        }
        if(start)
        {
            try { CheckPorts(true); }
            catch(InvalidOperationException ex) { errors.Add(ex.Message); }
        }
        foreach(var id in StackOrder(start))
        {
            token.ThrowIfCancellationRequested();
            var name=id switch {"engine"=>Engine.Name,"shell"=>Profile.Name,_=>ShellProfile.Shared[id]};
            try
            {
                bool running;
                int queue=0;
                string? ids=null;
                if(id=="engine")
                {
                    Port(Engine.Port,name,false);
                    if(start) running=!await VerifyEngineStartAsync(token);
                    else
                    {
                        await VerifyEngineStopAsync(token);
                        running=Listening(Engine.Port) || OwnedOllama(Engine)!=null;
                        if(!running && Engine.Kind==EngineProfile.Kobold && ProcessTreeController.IsExecutableRunning(Engine.Location))
                            throw new InvalidOperationException("Нет подтверждённого порта. Проверьте окно KoboldCpp.");
                    }
                }
                else if(id=="comfyui")
                {
                    int number=int.Parse(HostConfiguration.ComfyPort);
                    Port(number,name,false);
                    if(start) PathDiagnostics.Require(PathDiagnostics.Comfy());
                    running=Listening(number);
                    if(running)
                    {
                        var pid=await ProcessTreeController.FindListenerPidAsync(number,token);
                        if(pid==null || !ProcessTreeController.IsExpectedExecutable(pid.Value,HostConfiguration.ComfyPython))
                            throw new InvalidOperationException($"Порт {number} занят другим процессом.");
                        if(!start)
                        {
                            var snapshot=await ReadComfyAsync(token);
                            queue=snapshot.ActiveQueueCount;
                            ids=snapshot.QueueIds;
                            if(queue<0 || ids==null) throw new InvalidOperationException("Состояние очереди не подтверждено.");
                        }
                    }
                    else if(ProcessTreeController.IsExecutableRunning(HostConfiguration.ComfyPython))
                        throw new InvalidOperationException("Python работает без подтверждённого порта.");
                }
                else if(id=="shell" && !Profile.Libre && !Profile.Compose)
                {
                    PathDiagnostics.Require(Profile.Problem());
                    running=Owned(Profile)!=null || ProcessTreeController.IsExecutableRunning(Profile.FilePath);
                    if(Profile.Kind=="Open WebUI")
                    {
                        Port(Profile.Port,name,!running);
                        if(!start && running && Owned(Profile)==null)
                            throw new InvalidOperationException("Остановите внешний Open WebUI в исходной консоли.");
                    }
                }
                else
                {
                    steps.Add(await InspectGroupAsync(id,start,Port,token));
                    continue;
                }
                steps.Add(new(id,name,start!=running?[id]:[],queue>0?$"будут прерваны задания · {queue}":
                    running?"уже работает":"не запущен",queue){QueueIds=ids});
            }
            catch(Exception ex) when(!token.IsCancellationRequested) { errors.Add(name+" · "+ex.Message); }
        }
        token.ThrowIfCancellationRequested();
        return new(start,steps.ToArray(),errors.Distinct().ToArray());
    }

    // Execute stack plan, apply each step, handle group-specific actions and errors.
    internal async Task<string> ExecuteStackAsync(StackPlan plan,Action<string> progress,CancellationToken token)
    {
        plan.Verify(await PlanStackAsync(plan.Start,token));
        return await plan.RunAsync(async step=>{
            token.ThrowIfCancellationRequested();
            switch(step.Id)
            {
                case "engine":
                    if(plan.Start) await StartEngineAsync(token,true);
                    else { await VerifyEngineStopAsync(token); await StopEngineAsync(token); }
                    break;
                case "comfyui":
                    if(plan.Start) await StartComfyAsync(token);
                    else
                    {
                        await StopComfyAsync(step.Queue>0,token,step);
                    }
                    break;
                case "shell" when !Profile.Libre && !Profile.Compose:
                    if(plan.Start) await StartProfileAsync(token,true);
                    else await StopProfileAsync(token);
                    break;
                default:
                    await ApplyGroupAsync(step,plan.Start,progress,token);
                    break;
            }
        },progress);
    }

    // Execute only the approved service names, then verify every completed prefix.
    private async Task ApplyGroupAsync(StackStep step,bool start,Action<string> progress,CancellationToken token)
    {
        var current=await InspectGroupAsync(step.Id,start,(_,_,_)=>{},token);
        if(!step.Targets.SequenceEqual(current.Targets))
            throw new InvalidOperationException("Изменился состав действий Compose.");
        var done=new List<string>();
        try
        {
            foreach(var service in step.Targets)
            {
                var result=await StackComposeAsync(step.Id,[start?"start":"stop",service],token);
                EnsureCommandSucceeded(result,service);
                if(start) await Task.Delay(750,token);
                var states=await StackStatesAsync(step.Id,token);
                foreach(var name in done.Append(service))
                {
                    var state=states.GetValueOrDefault(name);
                    if(start ? state!="running" : state is not ("exited" or "created"))
                        throw new InvalidOperationException($"{name} · {state??"состояние неизвестно"}");
                }
                done.Add(service);
                progress(step.Name+" · "+service+" · "+(start?"запущен":"остановлен"));
            }
        }
        catch(Exception ex) when(!token.IsCancellationRequested)
        {
            throw new InvalidOperationException("Подтверждено в группе · "+(done.Count==0?"нет":string.Join(", ",done))+
                "\n"+ex.Message,ex);
        }
    }
}
