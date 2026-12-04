using Marquee.Core.Update;

namespace Marquee.Core.Tests.Update;

/// <summary>A scripted <see cref="IInstallProbe"/>: the mutex is a flag, running processes are a set, and each exit is a signal the test fires.</summary>
internal sealed class FakeInstallProbe : IInstallProbe
{
    private readonly Dictionary<int, TaskCompletionSource> _exits = [];

    public bool Mutex { get; set; }
    /// <summary>When set, a wait on a running process returns a task faulted with it.</summary>
    public Exception? WaitFault { get; set; }
    public HashSet<(int Pid, long Start)> Running { get; } = [];

    public bool SetupMutexExists() => Mutex;

    public bool IsRunning(int pid, long startFileTimeUtc) => Running.Contains((pid, startFileTimeUtc));

    public Task? WaitForExitAsync(int pid, long startFileTimeUtc, CancellationToken ct)
    {
        if (!IsRunning(pid, startFileTimeUtc)) return null;
        if (WaitFault is not null) return Task.FromException(WaitFault);
        if (!_exits.TryGetValue(pid, out var tcs)) _exits[pid] = tcs = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        ct.Register(() => tcs.TrySetCanceled(ct));
        return tcs.Task;
    }

    /// <summary>The process exits: it stops running and its waiters complete.</summary>
    public void Exit(int pid)
    {
        Running.RemoveWhere(r => r.Pid == pid);
        if (_exits.TryGetValue(pid, out var tcs)) tcs.TrySetResult();
    }
}
