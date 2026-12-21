// Test how runtime observations become dashboard history. Use sample measurements to exercise time ranges
// and summaries.

using System.Net.Http;
using AIControlPanel.Models;
using System.Text.Json;

namespace AIControlPanel.Services;

internal sealed partial class StackManager
{
    // Extract numeric speed value from JSON if valid and positive.
    internal static double? ParseSpeed(string json)
    {
        using var doc=JsonDocument.Parse(json);
        return doc.RootElement.ValueKind==JsonValueKind.Object &&
            doc.RootElement.TryGetProperty("last_eval_speed",out var field) &&
            field.ValueKind==JsonValueKind.Number && field.TryGetDouble(out var speed) &&
            speed>0 && double.IsFinite(speed) ? speed : null;
    }

    // Fetch and parse speed data from server with timeout and error handling.
    private static async Task<double?> ReadSpeedAsync(EngineProfile engine,CancellationToken token)
    {
        using var timeout=CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(750);
        try { return ParseSpeed(await EngineHttp.GetStringAsync(engine.BaseUrl+"/api/extra/perf",timeout.Token)); }
        catch(Exception ex) when(!token.IsCancellationRequested && ex is HttpRequestException or JsonException or OperationCanceledException or InvalidOperationException)
        {return null;}
    }
}

internal sealed record Metric(string Id,string Name,string Unit,string Hint,double? Ceiling=null);
internal sealed record Observation(DateTimeOffset Time,double?[] Values);
internal sealed record Measurement(DateTimeOffset Time,string Operation,double Seconds);

internal sealed class MonitorHistory
{
    public static readonly Metric[] Metrics=[
        new("cpu","CPU","%","Общая загрузка процессора между двумя чтениями",100),
        new("ram","RAM","%","Занятая доля физической памяти",100),
        new("gpu","GPU","%","Загрузка первой видеокарты NVIDIA",100),
        new("vram","VRAM","%","Доля занятой памяти первой видеокарты NVIDIA",100),
        new("gpuTemp","GPU · температура","°C","Датчик NVIDIA"),
        new("gpuPower","GPU · мощность","Вт","Потребление видеокарты по nvidia-smi"),
        new("cpuTemp","CPU · температура","°C","Нужен работающий LibreHardwareMonitor или OpenHardwareMonitor с датчиком CPU Package или Tctl/Tdie"),
        new("cpuPower","CPU · мощность","Вт","Нужен работающий аппаратный монитор с датчиком CPU Package"),
        new("systemDisk","Система · свободно","ГиБ","Место на системном томе"),
        new("panelDisk","Панель · свободно","ГиБ","Место на томе панели"),
        new("docker","Docker · запущено","служб","Запущенные службы в Compose-проекте LibreChat. Другие проекты не входят."),
        new("koboldSpeed","KoboldCpp · последний ответ","ток/с","Последняя скорость декодирования по /api/extra/perf. Значение может повторяться в простое.")
    ];
    private readonly Queue<Observation> rows=new();
    private readonly Queue<Measurement> events=new();
    private static double? Percent(ulong? used,ulong? total)=>total>0 && used<=total ? 100d*used/total : null;
    // Add system and GPU metrics to dashboard snapshot for monitoring.
    public void Add(DashboardSnapshot sample)
    {
        var s=sample.System;
        Append(new(s.CapturedAt,[s.CpuPercent,Percent(s.MemoryUsedBytes,s.MemoryTotalBytes),
            s.GpuPercent,Percent(s.GpuMemoryUsedBytes,s.GpuMemoryTotalBytes),s.GpuTemperatureC,s.GpuWatts,
            s.CpuTemperatureC,s.CpuWatts,s.CDriveFreeBytes/VramBudget.GiB,s.FDriveFreeBytes/VramBudget.GiB,
            sample.RunningContainers,sample.LastTokensPerSecond]));
    }
    public void Gap(DateTimeOffset time)=>Append(new(time,new double?[Metrics.Length]));
    // Add observation to queue and remove old entries beyond time window.
    private void Append(Observation row)
    {
        if(rows.Count>0 && row.Time<rows.Last().Time) Clear();
        rows.Enqueue(row);
        while(rows.Count>1440 || rows.Peek().Time<row.Time.AddHours(-1)) rows.Dequeue();
    }
    public Observation[] Window(DateTimeOffset end,int minutes)=>rows.Where(x=>x.Time>=end.AddMinutes(-minutes) && x.Time<=end).ToArray();
    // Record operation duration with timestamp and remove old entries beyond time window.
    public void Record(string operation,double seconds)
    {
        if(!double.IsFinite(seconds) || seconds<0) return;
        var now=DateTimeOffset.Now;
        events.Enqueue(new(now,operation,seconds));
        while(events.Count>100 || events.Peek().Time<now.AddHours(-1)) events.Dequeue();
    }
    public Measurement[] Events(DateTimeOffset end,int minutes)=>events.Where(x=>x.Time>=end.AddMinutes(-minutes) && x.Time<=end).Reverse().ToArray();
    public void Clear(){rows.Clear();events.Clear();}
}
