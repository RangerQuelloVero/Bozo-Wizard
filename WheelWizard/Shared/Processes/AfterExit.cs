using System.Diagnostics;
using System.Text;

namespace WheelWizard.Shared.Processes;

/// <summary>Windows does not let a running program replace or delete itself, so a hidden script does it a moment later.</summary>
public static class AfterExit
{
    public static ProcessStartInfo Run(int processId, string script)
    {
        var text = $"""
            $ProgressPreference = 'SilentlyContinue'
            Wait-Process -Id {processId} -Timeout 60 -ErrorAction SilentlyContinue
            {script}
            """;
        return new()
        {
            FileName = Path.Combine(Environment.SystemDirectory, "WindowsPowerShell", "v1.0", "powershell.exe"),
            ArgumentList =
            {
                "-NoProfile",
                "-NonInteractive",
                "-ExecutionPolicy",
                "Bypass",
                "-EncodedCommand",
                Convert.ToBase64String(Encoding.Unicode.GetBytes(text)),
            },
            UseShellExecute = false,
            CreateNoWindow = true,
            // Not the program's folder, which may have to go as well.
            WorkingDirectory = Path.GetTempPath(),
        };
    }
}
