using System.Diagnostics;

namespace Sleezer.Tests;

internal static class Tool
{
    /// <summary>Runs a command-line tool; one still running at the deadline is killed and fails the test.</summary>
    public static (int ExitCode, string Output, string Error) Run(string fileName, string[] args, int timeoutSeconds = 60)
    {
        ProcessStartInfo psi = new()
        {
            FileName = fileName,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
        };
        foreach (string arg in args)
            psi.ArgumentList.Add(arg);

        using Process proc = Process.Start(psi)!;
        // Both read at once: a full pipe on either would stall the tool.
        Task<string> output = proc.StandardOutput.ReadToEndAsync();
        Task<string> error = proc.StandardError.ReadToEndAsync();
        if (!proc.WaitForExit(TimeSpan.FromSeconds(timeoutSeconds)))
        {
            proc.Kill(entireProcessTree: true);
            proc.WaitForExit();
            throw new TimeoutException($"{fileName} {string.Join(' ', args)} ran past {timeoutSeconds}s");
        }
        return (proc.ExitCode, output.GetAwaiter().GetResult(), error.GetAwaiter().GetResult());
    }
}
