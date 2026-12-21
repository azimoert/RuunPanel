// Estimate available GPU memory and the cost of selected workloads. Use these estimates to explain risk
// before a memory-intensive operation.

namespace AIControlPanel.Services;

internal sealed record VramBudget(double? Required,double? Remaining,bool Warn,string Detail)
{
    internal const double GiB=1073741824d;
    internal const double Margin=1;
    public static double? Available(ulong? total,ulong? used)=>
        total is >0 && used.HasValue && used<=total ? (total.Value-used.Value)/GiB : null;

    // Calculate a suggested context size based on VRAM, bytes, and token limits, returning null if invalid.
    public static int? SuggestedContext(long bytes,double kv,int tokens,double? free)
    {
        if(free is not double available || !double.IsFinite(available) || bytes<=0 || kv<=0 || !double.IsFinite(kv))
            return null;
        var limit=((available-Margin)*GiB-bytes)/kv;
        if(limit>=tokens || limit<256) return null;
        return (int)Math.Floor(limit/256)*256;
    }

    // Assess whether the proposed generation workload needs a warning.
    public static bool GenerationRisk(double free,long? bytes,bool concurrent)=>
        free<Margin || (concurrent && bytes is long size && size/GiB>free);

    // Estimate VRAM budget, calculating required memory and providing a suggestion for context size.
    public static VramBudget Estimate(long bytes,double kv,int tokens,bool cpu,double? free)
    {
        if(cpu) return new(null,null,false,"CPU · веса не переносятся на GPU. Проверьте свободную RAM.");
        if(bytes<=0 || tokens<=0 || !double.IsFinite(kv) || kv<0)
            return new(null,null,true,"Недостаточно данных для оценки VRAM.");
        var cache=kv*tokens/GiB;
        var required=bytes/GiB+cache;
        var label=kv==0 ? $"Веса ≈ {required:0.00} GiB · кэш неизвестен" :
            $"≈ {required:0.00} GiB · веса {bytes/GiB:0.00} + KV {cache:0.00} GiB";
        if(free==null || !double.IsFinite(free.Value) || free<0)
            return new(required,null,true,label+" · нет свежих данных о свободной VRAM.");
        var left=free.Value-required;
        var result=left<0 ? $"не хватает ≈ {-left:0.00} GiB" :
            $"остаток ≈ {left:0.00} GiB"+(left<Margin ? " · малый запас" : "");
        var suggestion=SuggestedContext(bytes,kv,tokens,free) is int target ?
            $" Для запаса {Margin:0} GiB попробуйте контекст {target}." : "";
        return new(required,left,left<Margin || kv==0,$"{label} · свободно {free:0.00} GiB · {result}."+suggestion);
    }

    // List dependencies of a model, including shells, engines, and tasks that require it.
    public static string[] Dependencies(string key,ShellCatalog shells,EngineCatalog engines,TaskBook tasks)
    {
        var items=new List<string>();
        bool Uses(ShellProfile s)=>s.Dependencies.Contains(key);
        bool Needs(EngineProfile e)=>e.Dependencies.Contains(key);
        items.AddRange(shells.Profiles.Where(Uses).Select(s=>"Оболочка · "+s.Name));
        items.AddRange(engines.Profiles.Where(Needs).Select(e=>"Движок · "+e.Name));
        foreach(var (name,p) in tasks.Slots)
        {
            var shell=shells.Profiles.FirstOrDefault(x=>x.Id==p.Shell);
            var engine=engines.Profiles.FirstOrDefault(x=>x.Id==p.Engine);
            if((key==ShellProfile.ActiveEngine && p.Engine==engines.ActiveId) ||
               (key=="comfyui" && name is "Видео" or "Графика") ||
               (shell!=null && Uses(shell)) || (engine!=null && Needs(engine)))
                items.Add("Задача · "+name);
        }
        return items.Distinct().ToArray();
    }
}
