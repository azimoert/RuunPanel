// Run command-line tools with redirected output, cancellation and time limits. Return the exit status and
// streams for callers to interpret.

using System.Diagnostics;

namespace AIControlPanel.Services;

internal sealed record CommandResult(int ExitCode, string StandardOutput, string StandardError)
{
    public bool Succeeded => ExitCode == 0;
    public string CombinedOutput => string.Join(Environment.NewLine, new[] { StandardOutput.Trim(), StandardError.Trim() }.Where(x => x.Length > 0));
}

internal static class ProcessRunner
{
    // Run an external process with specified arguments, timeout, and cancellation support, capturing output
    // and handling failures.
    public static async Task<CommandResult> RunAsync(
        string fileName,
        IEnumerable<string> arguments,
        string? workingDirectory = null,
        TimeSpan? timeout = null,
        CancellationToken cancellationToken = default)
    {
        var startInfo = new ProcessStartInfo
        {
            FileName = fileName,
            WorkingDirectory = workingDirectory ?? Environment.CurrentDirectory,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        foreach (var argument in arguments)
            startInfo.ArgumentList.Add(argument);

        using var process = new Process { StartInfo = startInfo, EnableRaisingEvents = true };
        try
        {
            if (!process.Start())
                return new CommandResult(-1, "", $"Не удалось запустить {Path.GetFileName(fileName)}.");
        }
        catch (Exception ex)
        {
            return new CommandResult(-1, "", ex.Message);
        }

        var stdoutTask = process.StandardOutput.ReadToEndAsync(cancellationToken);
        var stderrTask = process.StandardError.ReadToEndAsync(cancellationToken);
        var waitTask = process.WaitForExitAsync(cancellationToken);
        var limit = timeout ?? TimeSpan.FromSeconds(15);
        var completed = await Task.WhenAny(waitTask, Task.Delay(limit, cancellationToken));
        if (completed != waitTask)
        {
            try { process.Kill(entireProcessTree: true); } catch { }
            return new CommandResult(-1, await stdoutTask, "Время ожидания команды истекло.");
        }

        await waitTask;
        return new CommandResult(process.ExitCode, await stdoutTask, await stderrTask);
    }
}
