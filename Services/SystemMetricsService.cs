// Sample system and GPU resources for the dashboard. Treat unavailable hardware counters separately from a
// measured zero.

using System.Globalization;
using System.Runtime.InteropServices;
using AIControlPanel.Models;

namespace AIControlPanel.Services;

internal sealed class SystemMetricsService
{
    private ulong? _lastIdle;
    private ulong? _lastKernel;
    private ulong? _lastUser;

    // Read system metrics including CPU, memory, GPU, and drive space.
    public async Task<SystemSnapshot> ReadAsync(CancellationToken cancellationToken = default)
    {
        var cpu = ReadCpuPercent();
        var memory = ReadMemory();
        var gpuTask = ReadGpuAsync(cancellationToken);
        var sensors = CpuSensorsAsync(cancellationToken);

        long? cFree = null;
        long? fFree = null;
        try { cFree = new DriveInfo(PanelPaths.SystemDrive).AvailableFreeSpace; } catch { }
        try { fFree = new DriveInfo(PanelPaths.ProjectDrive).AvailableFreeSpace; } catch { }

        GpuMetrics? gpu;
        try { gpu=await gpuTask; }
        catch(Exception ex) when(ex is IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception)
        { gpu=null; }
        var cpuSensors=await sensors;
        return new SystemSnapshot(
            cpu,
            memory?.Used,
            memory?.Total,
            gpu?.Name,
            gpu?.Utilization,
            gpu?.MemoryUsed,
            gpu?.MemoryTotal,
            gpu?.Temperature,
            cFree,
            fFree,
            DateTimeOffset.Now) { GpuWatts=gpu?.Watts, CpuTemperatureC=cpuSensors.Temp, CpuWatts=cpuSensors.Watts };
    }

    // Calculate CPU usage percentage from system times delta.
    private double? ReadCpuPercent()
    {
        if (!GetSystemTimes(out var idle, out var kernel, out var user))
            return null;

        var idleNow = ToUInt64(idle);
        var kernelNow = ToUInt64(kernel);
        var userNow = ToUInt64(user);
        double? value = null;
        if (_lastIdle is { } idleOld && _lastKernel is { } kernelOld && _lastUser is { } userOld)
        {
            var idleDelta = idleNow - idleOld;
            var totalDelta = (kernelNow - kernelOld) + (userNow - userOld);
            if (totalDelta > 0 && idleDelta <= totalDelta)
                value = Math.Clamp(100d * (totalDelta - idleDelta) / totalDelta, 0, 100);
        }
        _lastIdle = idleNow;
        _lastKernel = kernelNow;
        _lastUser = userNow;
        return value;
    }

    // Read total and used physical memory from system status.
    private static (ulong Used, ulong Total)? ReadMemory()
    {
        var status = new MemoryStatusEx { Length = (uint)Marshal.SizeOf<MemoryStatusEx>() };
        if (!GlobalMemoryStatusEx(ref status) || status.TotalPhysical == 0)
            return null;
        return (status.TotalPhysical - status.AvailablePhysical, status.TotalPhysical);
    }

    // Run nvidia-smi to get GPU metrics, parse output, return result.
    private static async Task<GpuMetrics?> ReadGpuAsync(CancellationToken cancellationToken)
    {
        var nvidiaSmi = FindNvidiaSmi();
        if (nvidiaSmi is null)
            return null;

        var result = await ProcessRunner.RunAsync(nvidiaSmi,
            ["--query-gpu=name,utilization.gpu,memory.used,memory.total,temperature.gpu,power.draw", "--format=csv,noheader,nounits"],
            timeout: TimeSpan.FromSeconds(4), cancellationToken: cancellationToken);
        if (!result.Succeeded)
            return null;

        var line = result.StandardOutput.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries).FirstOrDefault();
        if (line is null)
            return null;
        return ParseGpu(line);
    }

    // Parse GPU metrics from CSV line, validate and convert to structured data.
    internal static GpuMetrics? ParseGpu(string line)
    {
        var fields=line.Split(',',StringSplitOptions.TrimEntries);
        if(fields.Length<5) return null;
        double? Number(int i,double max)=>i<fields.Length &&
            double.TryParse(fields[i],NumberStyles.Float,CultureInfo.InvariantCulture,out var n) &&
            n>=0 && n<=max ? n : null;
        ulong? Bytes(int i)=>ulong.TryParse(fields[i],NumberStyles.Integer,CultureInfo.InvariantCulture,out var n) &&
            n<=ulong.MaxValue/1048576 ? n*1048576 : null;
        var used=Bytes(2);
        var total=Bytes(3);
        if(total is null or 0 || used>total) used=total=null;
        return new(fields[0],Number(1,100),used,total,Number(4,200),Number(5,10000));
    }

    private Task<(double? Temp,double? Watts)>? _sensorRead;
    // Read CPU sensor data asynchronously with timeout.
    private async Task<(double? Temp,double? Watts)> CpuSensorsAsync(CancellationToken token)
    {
        // Never queue more work behind a stalled optional WMI provider.
        if(_sensorRead is { IsCompleted:false }) return default;
        _sensorRead=Task.Run(ReadCpuSensors,token);
        try { return await _sensorRead.WaitAsync(TimeSpan.FromMilliseconds(800),token); }
        catch(TimeoutException) { return default; }
    }

    // Read CPU temperature and power from hardware monitoring tools.
    private static (double?,double?) ReadCpuSensors()
    {
        foreach(var provider in new[]{"LibreHardwareMonitor","OpenHardwareMonitor"})
        {
            try
            {
                var processes=System.Diagnostics.Process.GetProcessesByName(provider);
                foreach(var process in processes) process.Dispose();
                if(processes.Length==0) continue;
                dynamic locator=Activator.CreateInstance(Type.GetTypeFromProgID("WbemScripting.SWbemLocator")!)!;
                dynamic service=locator.ConnectServer(".", @"root\"+provider);
                double? temp=null,watts=null;
                foreach(dynamic sensor in service.ExecQuery("SELECT Name, SensorType, Value, Identifier FROM Sensor WHERE Name='CPU Package' OR Name='CPU (Tctl/Tdie)'"))
                {
                    if(!((string)sensor.Identifier).Contains("cpu",StringComparison.OrdinalIgnoreCase)) continue;
                    object? raw=sensor.Value;
                    if(raw==null) continue;
                    var value=Convert.ToDouble(raw,CultureInfo.InvariantCulture);
                    if(sensor.SensorType=="Temperature" && value is >=0 and <=150) temp=value;
                    if(sensor.SensorType=="Power" && value is >=0 and <=3000) watts=value;
                }
                if(temp!=null || watts!=null) return (temp,watts);
            }
            catch(Exception) { /* Optional provider unavailable. */ }
        }
        return default;
    }

    // Find nvidia-smi executable path in system or environment variables.
    private static string? FindNvidiaSmi()
    {
        var systemPath = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "System32", "nvidia-smi.exe");
        if (File.Exists(systemPath))
            return systemPath;
        var path = Environment.GetEnvironmentVariable("PATH")?.Split(Path.PathSeparator)
            .Select(folder => Path.Combine(folder, "nvidia-smi.exe"))
            .FirstOrDefault(File.Exists);
        return path;
    }

    private static ulong ToUInt64(System.Runtime.InteropServices.ComTypes.FILETIME time) =>
        ((ulong)(uint)time.dwHighDateTime << 32) | (uint)time.dwLowDateTime;

    internal sealed record GpuMetrics(string Name,double? Utilization,ulong? MemoryUsed,ulong? MemoryTotal,double? Temperature,double? Watts);

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Auto)]
    private struct MemoryStatusEx
    {
        public uint Length;
        public uint MemoryLoad;
        public ulong TotalPhysical;
        public ulong AvailablePhysical;
        public ulong TotalPageFile;
        public ulong AvailablePageFile;
        public ulong TotalVirtual;
        public ulong AvailableVirtual;
        public ulong AvailableExtendedVirtual;
    }

    // Read physical memory counters from Windows.
    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GlobalMemoryStatusEx(ref MemoryStatusEx buffer);

    // Import native method to retrieve system idle, kernel, and user times.
    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetSystemTimes(
        out System.Runtime.InteropServices.ComTypes.FILETIME idleTime,
        out System.Runtime.InteropServices.ComTypes.FILETIME kernelTime,
        out System.Runtime.InteropServices.ComTypes.FILETIME userTime);
}
