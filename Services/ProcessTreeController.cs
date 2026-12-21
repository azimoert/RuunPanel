// Identify processes associated with local listeners. Verify executable ownership before terminating a
// process tree on the user's behalf.

using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;

namespace AIControlPanel.Services;

internal static class ProcessTreeController
{
    private const uint SnapshotProcess = 0x00000002;
    private static readonly Regex ListenLine = new(
        @"\s127\.0\.0\.1:(?<port>\d+)\s+\S+\s+LISTENING\s+(?<pid>\d+)\b",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    // Find the process ID listening on a specific port using netstat, throwing an error if the command fails.
    public static async Task<int?> FindListenerPidAsync(int port, CancellationToken cancellationToken = default)
    {
        var result = await ProcessRunner.RunAsync("netstat.exe", ["-ano", "-p", "tcp"], timeout: TimeSpan.FromSeconds(5), cancellationToken: cancellationToken);
        if (!result.Succeeded)
            throw new InvalidOperationException(string.IsNullOrWhiteSpace(result.StandardError) ? "netstat завершился с ошибкой." : result.StandardError.Trim());

        foreach (var line in result.StandardOutput.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries))
        {
            var match = ListenLine.Match(line);
            if (match.Success && int.TryParse(match.Groups["port"].Value, out var foundPort) && foundPort == port
                && int.TryParse(match.Groups["pid"].Value, out var pid))
                return pid;
        }
        return null;
    }

    // Verify if a process with a given PID matches the expected executable path, handling access exceptions.
    public static bool IsExpectedExecutable(int pid, string expectedPath)
    {
        try
        {
            using var process = Process.GetProcessById(pid);
            var path = process.MainModule?.FileName;
            if (path==null) return false;
            if (PathsEqual(path,expectedPath)) return true;
            // Windows venv launches a child from the interpreter home. Require both identities.
            if (!PathsEqual(expectedPath,HostConfiguration.ComfyPython) ||
                !Path.GetFileName(expectedPath).Equals("python.exe",StringComparison.OrdinalIgnoreCase)) return false;
            var config=Path.Combine(Path.GetDirectoryName(expectedPath)!,"..","pyvenv.cfg");
            if (!File.Exists(config)) return false;
            var home=File.ReadLines(config).Take(20).FirstOrDefault(line=>line.StartsWith("home = ",StringComparison.OrdinalIgnoreCase))?[7..].Trim();
            if (home==null || !ModelLibrary.Local(home) || !PathsEqual(path,Path.Combine(home,"python.exe"))) return false;
            var parentId=GetProcessTree().FirstOrDefault(e=>e.ProcessId==pid).ParentProcessId;
            if(parentId<=0) return false;
            using var parent=Process.GetProcessById(parentId);
            return parent.StartTime<=process.StartTime && parent.MainModule?.FileName is string launcher &&
                PathsEqual(launcher,expectedPath);
        }
        catch (Exception ex) when (ex is ArgumentException or Win32Exception or InvalidOperationException or IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    // Check if an executable with the specified path is currently running, ignoring irrelevant processes.
    public static bool IsExecutableRunning(string expectedPath)
    {
        if (string.IsNullOrWhiteSpace(expectedPath)) return false;
        var executableName = Path.GetFileNameWithoutExtension(expectedPath);
        foreach (var process in Process.GetProcessesByName(executableName))
        {
            using (process)
            {
                try
                {
                    if (process.MainModule?.FileName is { } path && PathsEqual(path, expectedPath))
                        return true;
                }
                catch (Exception ex) when (ex is Win32Exception or InvalidOperationException) { }
            }
        }
        return false;
    }

    // Identify the expected listener before stopping its process tree.
    public static async Task StopListenerTreeAsync(int port, string expectedExecutable, CancellationToken cancellationToken = default)
    {
        var pid = await FindListenerPidAsync(port, cancellationToken);
        if (pid is null)
            return;
        if (!IsExpectedExecutable(pid.Value, expectedExecutable))
            throw new InvalidOperationException($"[PORT_IN_USE] Порт {port} занят другим приложением. Пульт не будет его останавливать.");

        var tree = GetProcessTree();
        var entries = tree.ToDictionary(x => x.ProcessId);
        var rootPid = pid.Value;
        var cursor = rootPid;
        var seen = new HashSet<int> { cursor };
        // Walk up only through matching executables so the parent shell stays outside the kill tree.
        while (entries.TryGetValue(cursor, out var entry) && entry.ParentProcessId > 0 && seen.Add(entry.ParentProcessId))
        {
            if (!entries.TryGetValue(entry.ParentProcessId, out var parent) || !IsExpectedExecutable(parent.ProcessId, expectedExecutable))
                break;
            rootPid = parent.ProcessId;
            cursor = parent.ProcessId;
        }

        try
        {
            using var root = Process.GetProcessById(rootPid);
            root.Kill(entireProcessTree: true);
            await root.WaitForExitAsync(cancellationToken).WaitAsync(TimeSpan.FromSeconds(10), cancellationToken);
        }
        catch (Exception ex) when (ex is ArgumentException or Win32Exception or InvalidOperationException or TimeoutException)
        {
            var stillListening = await FindListenerPidAsync(port, cancellationToken);
            if (stillListening is not null)
                throw new InvalidOperationException($"Не удалось остановить модуль на порту {port}: {ex.Message}");
        }
    }

    // Retrieve a list of all running processes using the Toolhelp32Snapshot API, handling snapshot errors.
    private static IReadOnlyList<ProcessEntry> GetProcessTree()
    {
        var snapshot = CreateToolhelp32Snapshot(SnapshotProcess, 0);
        if (snapshot == IntPtr.Zero || snapshot == new IntPtr(-1))
            throw new Win32Exception(Marshal.GetLastWin32Error());

        try
        {
            var entry = new ProcessEntry { Size = (uint)Marshal.SizeOf<ProcessEntry>() };
            var entries = new List<ProcessEntry>();
            if (Process32First(snapshot, ref entry))
            {
                do
                {
                    entries.Add(entry);
                    entry.Size = (uint)Marshal.SizeOf<ProcessEntry>();
                } while (Process32Next(snapshot, ref entry));
            }
            return entries;
        }
        finally
        {
            CloseHandle(snapshot);
        }
    }

    // Compare local paths using Windows case rules.
    private static bool PathsEqual(string left, string right) =>
        string.Equals(Path.GetFullPath(left).TrimEnd('\\'), Path.GetFullPath(right).TrimEnd('\\'), StringComparison.OrdinalIgnoreCase);

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct ProcessEntry
    {
        public uint Size;
        public uint Usage;
        public int ProcessId;
        public UIntPtr DefaultHeapId;
        public uint ModuleId;
        public uint Threads;
        public int ParentProcessId;
        public int PriorityClassBase;
        public uint Flags;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)] public string ExecutableName;
    }

    // Capture the process table for parent and child lookup.
    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr CreateToolhelp32Snapshot(uint flags, uint processId);

    // Read the first entry from the process snapshot.
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool Process32First(IntPtr snapshot, ref ProcessEntry entry);

    // Advance through the snapshot to find related processes.
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool Process32Next(IntPtr snapshot, ref ProcessEntry entry);

    // Release the process snapshot handle after enumeration.
    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CloseHandle(IntPtr handle);
}
