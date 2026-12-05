using System.Diagnostics;
using System.Runtime.InteropServices;

namespace Marquee.Core.Update;

/// <summary>What the machine says about an install in flight: Setup's mutex, and whether a process from the pending record still runs.</summary>
public interface IInstallProbe
{
    /// <summary>Whether the <c>MarqueeSetup</c> mutex exists (Setup holds it for the whole install).</summary>
    bool SetupMutexExists();

    /// <summary>Whether <paramref name="pid"/> is running and its start time (UTC FILETIME) is <paramref name="startFileTimeUtc"/>; a reused pid is not.</summary>
    bool IsRunning(int pid, long startFileTimeUtc);

    /// <summary>
    /// A task that completes when that process exits (an event wait on its handle, no timeout), or null when it isn't running with
    /// that start time. Cancelling <paramref name="ct"/> cancels the task.
    /// </summary>
    Task? WaitForExitAsync(int pid, long startFileTimeUtc, CancellationToken ct);
}

/// <summary>The real probe. Every call is guarded: a failure reads as no mutex, or not running.</summary>
public sealed partial class WindowsInstallProbe(bool ignoreMutex = false) : IInstallProbe
{
    /// <summary>The name in the installer's <c>SetupMutex=</c>.</summary>
    public const string SetupMutexName = "MarqueeSetup";

    private const uint Synchronize = 0x00100000;

    [LibraryImport("kernel32.dll", EntryPoint = "OpenMutexW", StringMarshalling = StringMarshalling.Utf16, SetLastError = true)]
    private static partial nint OpenMutex(uint desiredAccess, [MarshalAs(UnmanagedType.Bool)] bool inheritHandle, string name);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool CloseHandle(nint handle);

    public bool SetupMutexExists()
    {
        if (ignoreMutex) return false;
        try
        {
            var handle = OpenMutex(Synchronize, false, SetupMutexName);
            if (handle == 0) return false;
            CloseHandle(handle);
            return true;
        }
        catch (Exception) { return false; }
    }

    public bool IsRunning(int pid, long startFileTimeUtc)
    {
        try
        {
            using var p = Open(pid, startFileTimeUtc);
            return p is not null;
        }
        catch (Exception) { return false; }
    }

    public Task? WaitForExitAsync(int pid, long startFileTimeUtc, CancellationToken ct)
    {
        try
        {
            var p = Open(pid, startFileTimeUtc);
            return p is null ? null : WaitAndDispose(p, ct);
        }
        catch (Exception) { return null; }
    }

    private static async Task WaitAndDispose(Process p, CancellationToken ct)
    {
        using (p)
        {
            try { await p.WaitForExitAsync(ct).ConfigureAwait(false); }
            catch (OperationCanceledException) { throw; }
            catch (Exception) { /* a handle that can't be waited on reads as exited */ }
        }
    }

    // The process, when it runs now and started at exactly that time; otherwise null (the caller never owns a rejected process).
    private static Process? Open(int pid, long startFileTimeUtc)
    {
        var p = Process.GetProcessById(pid);
        try
        {
            if (!p.HasExited && p.StartTime.ToFileTimeUtc() == startFileTimeUtc) return p;
        }
        catch (Exception) { }
        p.Dispose();
        return null;
    }
}
