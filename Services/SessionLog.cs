// Write panel events to per-session logs and enforce the selected retention period. Keep cleanup scoped to
// the panel's own files.

using System.Text.RegularExpressions;

namespace AIControlPanel.Services;

internal sealed class SessionLog : IDisposable
{
    private readonly string _folder;
    private readonly object _gate = new();
    private StreamWriter? _writer;
    private bool _closed;
    private string Policy => Path.Combine(_folder, "retention-days.txt");
    private static readonly int[] Days = [0, 1, 3, 7, 14, 30, 60, 90, 180, 365];
    public static string[] Options => Days.Select(n => n == 0 ? "Без удаления" : $"{n} дн.").ToArray();
    public int Index { get; private set; }
    public string? Error { get; private set; }

    // Initialize a session log in a specified folder, loading retention policy and handling errors.
    public SessionLog(string folder)
    {
        _folder = folder;
        try
        {
            Prepare();
            if (File.Exists(Policy) && int.TryParse(File.ReadAllText(Policy), out var days))
                Index = Math.Max(0, Array.IndexOf(Days, days));
        }
        catch (Exception ex) { Error = ex.Message; }
    }

    // Prepare the session log directory, throwing an error if it is a symbolic link.
    private void Prepare()
    {
        var dir = Directory.CreateDirectory(_folder);
        if ((dir.Attributes & FileAttributes.ReparsePoint) != 0)
            throw new IOException("Папка журналов является ссылкой.");
    }

    // Set the active policy file by creating a temporary file and moving it to the target policy path.
    public void SetPolicy(int index)
    {
        Prepare();
        var temp = Policy + "." + Guid.NewGuid().ToString("N");
        File.WriteAllText(temp, Days[index].ToString());
        File.Move(temp, Policy, true);
        Index = index;
    }

    // Write a log entry to a new file with a timestamp and GUID, ensuring the writer is prepared and locked.
    public void Write(string entry)
    {
        lock (_gate)
        {
            if (_closed) return;
            try
            {
                if (_writer == null)
                {
                    Prepare();
                    var path = Path.Combine(_folder, $"ruun-{DateTime.Now:yyyyMMdd-HHmmss}-{Guid.NewGuid():N}.log");
                    _writer = new StreamWriter(new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.Read)) { AutoFlush = true };
                }
                _writer.WriteLine($"{DateTime.Now:yyyy-MM-dd} {entry}");
            }
            catch (Exception ex) { Error = ex.Message; }
        }
    }

    // Delete old log files based on the retention policy, skipping files that are in use or invalid.
    public (int Deleted, int Skipped) Clean(bool all)
    {
        lock (_gate)
        {
            if (!all && Index == 0) return (0, 0);
            Prepare();
            if (all) CloseWriter();
            var cutoff = DateTime.UtcNow.AddDays(-Days[Index]);
            int deleted = 0, skipped = 0;
            foreach (var file in new DirectoryInfo(_folder).EnumerateFiles("ruun-*.log"))
            {
                if (!Regex.IsMatch(file.Name, @"^ruun-[0-9]{8}-[0-9]{6}-[a-f0-9]{32}\.log$")) continue;
                try
                {
                    if ((file.Attributes & FileAttributes.ReparsePoint) != 0 ||
                        (!all && file.LastWriteTimeUtc >= cutoff) ||
                        (_writer?.BaseStream as FileStream)?.Name == file.FullName) continue;
                    file.Delete();
                    deleted++;
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { skipped++; }
            }
            return (deleted, skipped);
        }
    }

    // Dispose of the log writer and reset it to null, handling any exceptions during disposal.
    private void CloseWriter()
    {
        try { _writer?.Dispose(); }
        catch (Exception ex) { Error = ex.Message; }
        finally { _writer = null; }
    }

    // Mark the log system as closed and dispose of the writer to prevent further writes.
    public void Dispose()
    {
        lock (_gate) { _closed = true; CloseWriter(); }
    }
}
