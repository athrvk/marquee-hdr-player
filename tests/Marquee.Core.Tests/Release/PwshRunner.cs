using System.ComponentModel;
using System.Diagnostics;
using System.Text;

namespace Marquee.Core.Tests.Release;

/// <summary>
/// Runs a PowerShell 7 script as a child process: <c>pwsh -NoProfile -NonInteractive -File &lt;script&gt; &lt;args&gt;</c>. Arguments go through
/// <see cref="ProcessStartInfo.ArgumentList"/> (no string quoting). A missing <c>pwsh</c> fails the test; it never skips it.
/// The 60 s wait is a hang guard only; no test asserts on how long a script took.
/// </summary>
internal static class PwshRunner
{
    private static readonly TimeSpan HangGuard = TimeSpan.FromSeconds(60);

    internal static (int ExitCode, string StdOut, string StdErr) Run(string script, params string[] args)
        => Run(script, null, args);

    internal static (int ExitCode, string StdOut, string StdErr) Run(string script, IReadOnlyDictionary<string, string>? environment, params string[] args)
    {
        var info = new ProcessStartInfo("pwsh")
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            RedirectStandardInput = true,
            UseShellExecute = false,
            CreateNoWindow = true,
            StandardOutputEncoding = new UTF8Encoding(false),
            StandardErrorEncoding = new UTF8Encoding(false),
        };
        foreach (var a in new[] { "-NoProfile", "-NonInteractive", "-File", script }) info.ArgumentList.Add(a);
        foreach (var a in args) info.ArgumentList.Add(a);
        if (environment is not null)
            foreach (var (k, v) in environment) info.Environment[k] = v;

        Process process;
        try
        {
            process = Process.Start(info) ?? throw new InvalidOperationException("pwsh did not start");
        }
        catch (Win32Exception e)
        {
            throw new InvalidOperationException("PowerShell 7 (pwsh) must be on PATH to run the release script tests: " + e.Message, e);
        }

        using (process)
        {
            process.StandardInput.Close();
            var stdout = process.StandardOutput.ReadToEndAsync();
            var stderr = process.StandardError.ReadToEndAsync();
            if (!process.WaitForExit(HangGuard))
            {
                try { process.Kill(entireProcessTree: true); } catch (InvalidOperationException) { }
                throw new TimeoutException($"{Path.GetFileName(script)} hung for {HangGuard.TotalSeconds:0} s (hang guard)");
            }
            process.WaitForExit();
            return (process.ExitCode, stdout.GetAwaiter().GetResult(), stderr.GetAwaiter().GetResult());
        }
    }
}
