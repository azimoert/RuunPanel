// Describe a component's reported health and available state. Dashboard snapshots combine module
// observations with system measurements.

namespace AIControlPanel.Models;

public enum ModuleHealth
{
    Unknown,
    Offline,
    Online,
    Busy,
    Warning
}

public sealed record ModuleStatus(
    string Id,
    string Title,
    string Subtitle,
    ModuleHealth Health,
    string State,
    string Detail,
    bool IsRunning,
    bool CanReleaseMemory = false,
    bool PartialGroup = false,
    bool Restarting = false)
{
    public bool ContainerOnly {get;init;}
}

public sealed record SystemSnapshot(
    double? CpuPercent,
    ulong? MemoryUsedBytes,
    ulong? MemoryTotalBytes,
    string? GpuName,
    double? GpuPercent,
    ulong? GpuMemoryUsedBytes,
    ulong? GpuMemoryTotalBytes,
    double? GpuTemperatureC,
    long? CDriveFreeBytes,
    long? FDriveFreeBytes,
    DateTimeOffset CapturedAt)
{
    public double? GpuWatts {get;init;}
    public double? CpuTemperatureC {get;init;}
    public double? CpuWatts {get;init;}
}

public sealed record DashboardSnapshot(
    IReadOnlyList<ModuleStatus> Modules,
    SystemSnapshot System,
    string Summary,
    string SummaryDetail)
{
    public bool? ComfyCuda {get;init;}
    public int? RunningContainers {get;init;}
    public double? LastTokensPerSecond {get;init;}
}
