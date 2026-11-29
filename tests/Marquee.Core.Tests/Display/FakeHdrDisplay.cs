using Marquee.Core.Display;

namespace Marquee.Core.Tests.Display;

/// <summary>In-memory display: per-target supported/enabled state, records every Set call, and can be told to fail.</summary>
internal sealed class FakeHdrDisplay : IHdrDisplay
{
    public DisplayTarget? WindowTarget { get; set; }
    public HashSet<DisplayTarget> Supported { get; } = [];
    public HashSet<DisplayTarget> Enabled { get; } = [];
    public List<(DisplayTarget Target, bool Enabled)> SetCalls { get; } = [];

    /// <summary>Stable ids (monitor device paths) of the currently connected targets.</summary>
    public Dictionary<DisplayTarget, string> StableIds { get; } = [];

    /// <summary>When set, TrySetHdrEnabled fails with this error.</summary>
    public string? FailWith { get; set; }

    /// <summary>Called inside TrySetHdrEnabled before the change, e.g. to check what is on disk at that moment.</summary>
    public Action<DisplayTarget, bool>? OnSet { get; set; }

    public DisplayTarget? TargetForWindow(IntPtr hwnd) => WindowTarget;

    public bool IsHdrSupported(DisplayTarget t) => Supported.Contains(t);

    public bool IsHdrEnabled(DisplayTarget t) => Enabled.Contains(t);

    public string? StableId(DisplayTarget t) => StableIds.GetValueOrDefault(t);

    public DisplayTarget? Resolve(string stableId)
    {
        foreach (var (target, id) in StableIds)
        {
            if (string.Equals(id, stableId, StringComparison.OrdinalIgnoreCase)) return target;
        }
        return null;
    }

    public bool TrySetHdrEnabled(DisplayTarget t, bool enabled, out string? error)
    {
        OnSet?.Invoke(t, enabled);
        SetCalls.Add((t, enabled));
        if (FailWith is not null)
        {
            error = FailWith;
            return false;
        }
        if (enabled) Enabled.Add(t);
        else Enabled.Remove(t);
        error = null;
        return true;
    }
}
