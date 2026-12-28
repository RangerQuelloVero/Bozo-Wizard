using System.Diagnostics;

namespace WheelWizard.Shared.Processes;

/// <summary>Runs a program to its end, without a window, reading along with what it writes.</summary>
public interface IProcessRunner
{
    /// <summary>Gives the exit code. Cancelling also ends every program it started itself.</summary>
    /// <param name="onLine">Gets every line of output and errors, from any thread, one at a time.</param>
    Task<int> RunAsync(ProcessStartInfo startInfo, Action<string> onLine, CancellationToken cancellationToken);
}

public sealed class ProcessRunner : IProcessRunner
{
    public async Task<int> RunAsync(ProcessStartInfo startInfo, Action<string> onLine, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        startInfo.UseShellExecute = false;
        startInfo.CreateNoWindow = true;
        startInfo.RedirectStandardOutput = true;
        startInfo.RedirectStandardError = true;

        var gate = new Lock();
        using var process = new Process { StartInfo = startInfo };
        process.OutputDataReceived += (_, e) => Report(e.Data);
        process.ErrorDataReceived += (_, e) => Report(e.Data);
        process.Start();
        StayInBackground(process);
        process.BeginOutputReadLine();
        process.BeginErrorReadLine();
        // Runs inside Cancel itself, so nothing is left behind when the launcher closes right after it.
        await using (cancellationToken.Register(() => Kill(process)))
            await process.WaitForExitAsync(CancellationToken.None);
        cancellationToken.ThrowIfCancellationRequested();
        return process.ExitCode;

        void Report(string? line)
        {
            if (line == null)
                return;
            lock (gate)
                onLine(line);
        }
    }

    /// <summary>Long work may use the whole CPU, but gives way to what the person is doing. Its own programs inherit this.</summary>
    private static void StayInBackground(Process process)
    {
        try
        {
            process.PriorityClass = ProcessPriorityClass.BelowNormal;
        }
        catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            // It had already ended.
        }
    }

    private static void Kill(Process process)
    {
        try
        {
            process.Kill(entireProcessTree: true);
        }
        catch (Exception ex) when (ex is InvalidOperationException or AggregateException or System.ComponentModel.Win32Exception)
        {
            // It had just ended by itself.
        }
    }
}
