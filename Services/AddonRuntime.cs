// Probe and control the selected integration for each role. Dispatch actions according to the profile's
// launch mechanism and supported capabilities.

using System.Net.Http;
using AIControlPanel.Models;

namespace AIControlPanel.Services;

internal sealed record AddonState(bool Ready,string Detail,bool Running=false,string? ContainerId=null);

internal sealed partial class StackManager
{
    // Parse Docker container inspection output into a structured add-on state.
    internal static AddonState InspectAddon(string name,string output)
    {
        var fields=output.Trim().Split('|');
        if(fields.Length!=5 || fields[0]!="/"+name || fields[1].Length!=64 || !fields[1].All(Uri.IsHexDigit))
            throw new InvalidOperationException("Docker не подтвердил точное имя и ID контейнера.");
        if(fields[4] is not ("" or "<no value>"))
            throw new InvalidOperationException("Контейнер управляется Compose. Используйте профиль проекта.");
        var running=fields[2] is "running" or "restarting" or "paused";
        return new(fields[2]=="running" && fields[3] is "" or "healthy",
            string.Join(" · ",fields[2..4].Where(s=>s!="")),running,fields[1]);
    }

    // Run Docker commands, handling errors and ensuring successful execution.
    private static async Task<string> AddonDocker(string[] args,CancellationToken token)
    {
        var docker=ResolveDockerExecutable(out var error);
        if(error!=null) throw new InvalidOperationException(error);
        var result=await ProcessRunner.RunAsync(docker,args,timeout:TimeSpan.FromSeconds(45),cancellationToken:token);
        if(!result.Succeeded) throw new InvalidOperationException("Docker · "+Diagnostics.Explain(new InvalidOperationException(result.StandardError.Trim())));
        return result.StandardOutput;
    }

    // Check the status of an add-on, handling special cases like LibreChat and Compose.
    internal async Task<AddonState> ProbeAddonAsync(Addon p,CancellationToken token)
    {
        if(p.LibreOnly && !Profile.Libre) return new(false,"Доступно при активной оболочке LibreChat.");
        if(p.BuiltIn && p.Managed)
        {
            var status=await ReadModuleAsync(p.Id,token);
            return new(status.Health is ModuleHealth.Online or ModuleHealth.Busy,status.State+" · "+status.Detail,status.IsRunning);
        }
        if(p.Kind==Addon.FileCheck || p.Id is "bge" or "mcp-comfy")
        {
            var issue=PathDiagnostics.Check(p.Name,p.Target);
            return new(issue==null,issue ?? "Файл найден. Выполнение не проверялось.");
        }
        if(p.Kind==Addon.LocalApi)
        {
            using var response=await EngineHttp.GetAsync(p.Target,HttpCompletionOption.ResponseHeadersRead,token);
            return new(response.IsSuccessStatusCode,"HTTP "+(int)response.StatusCode);
        }
        if(p.Kind==Addon.Container)
        {
            const string format="{{.Name}}|{{.Id}}|{{.State.Status}}|{{if .State.Health}}{{.State.Health.Status}}{{end}}|{{index .Config.Labels \"com.docker.compose.project\"}}";
            return InspectAddon(p.Target,await AddonDocker(["container","inspect","--format",format,p.Target],token));
        }
        return new(false,"Требуется ручная проверка · "+p.Target);
    }

    // Generate a report of all add-on statuses, handling errors gracefully.
    internal async Task<string> CheckAddonsAsync(AddonCatalog catalog,string? id,CancellationToken token)
    {
        var report=new List<string>();
        var plan=id==null ? Addon.Roles.SelectMany(role=>catalog.Plan(catalog.Active(role).Id)).DistinctBy(x=>x.Id) : catalog.Plan(id);
        foreach(var item in plan)
        {
            try
            {
                var state=await ProbeAddonAsync(item,token);
                report.Add(item.Caption+" · "+state.Detail);
            }
            catch(Exception ex) when(!token.IsCancellationRequested) { report.Add(item.Name+" · "+ex.Message); }
        }
        return string.Join("\n",report);
    }

    // Ensure no running add-ons depend on the target before modifying it.
    internal async Task GuardAddonConsumersAsync(AddonCatalog catalog,string id,CancellationToken token)
    {
        foreach(var consumer in catalog.Custom.Where(x=>x.Kind==Addon.Container && x.Id!=id && catalog.Plan(x.Id).Any(d=>d.Id==id)))
            if((await ProbeAddonAsync(consumer,token)).Running)
                throw new InvalidOperationException("Сначала остановите "+consumer.Name);
    }

    // Start, stop, or restart a container, verifying Docker confirms the change.
    internal async Task<string> ChangeAddonAsync(AddonCatalog catalog,string id,string action,CancellationToken token)
    {
        var item=catalog.Get(id);
        if(item.Kind!=Addon.Container || action is not ("start" or "stop" or "restart"))
            throw new InvalidOperationException("Недоступная команда.");
        if(action!="stop")
        foreach(var dep in catalog.Plan(id).Where(d=>d.Id!=id))
        {
            var status=await ProbeAddonAsync(dep,token);
            if(!status.Ready) throw new InvalidOperationException($"Проверьте зависимость {dep.Name} · {status.Detail}");
        }
        if(action!="start") await GuardAddonConsumersAsync(catalog,id,token);
        var before=await ProbeAddonAsync(item,token);
        if((action=="start")==before.Running)
            throw new InvalidOperationException("Команда не соответствует состоянию · "+before.Detail);
        await AddonDocker(["container",action,before.ContainerId!],token);
        var after=await ProbeAddonAsync(item,token);
        if(after.ContainerId!=before.ContainerId || after.Running!=(action!="stop"))
            throw new InvalidOperationException("Docker не подтвердил переход · "+after.Detail);
        return item.Name+" · "+after.Detail;
    }
}
