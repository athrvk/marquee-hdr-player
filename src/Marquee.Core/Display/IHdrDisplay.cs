namespace Marquee.Core.Display;

/// <summary>Reads and switches the Windows HDR setting of a display. Implementations never throw.</summary>
public interface IHdrDisplay
{
    /// <summary>The target showing most of the window, or null when it cannot be found.</summary>
    DisplayTarget? TargetForWindow(IntPtr hwnd);

    bool IsHdrSupported(DisplayTarget t);

    bool IsHdrEnabled(DisplayTarget t);

    /// <summary>
    /// An id for the monitor on <paramref name="t"/> that survives reboots and driver restarts (the monitor device path),
    /// or null when it cannot be read. <see cref="DisplayTarget.AdapterLuid"/> does not survive them.
    /// </summary>
    string? StableId(DisplayTarget t);

    /// <summary>The currently active target whose <see cref="StableId"/> is <paramref name="stableId"/>, or null.</summary>
    DisplayTarget? Resolve(string stableId);

    /// <summary>Switches HDR on or off. Returns false with a reason in <paramref name="error"/> when Windows refuses.</summary>
    bool TrySetHdrEnabled(DisplayTarget t, bool enabled, out string? error);
}
