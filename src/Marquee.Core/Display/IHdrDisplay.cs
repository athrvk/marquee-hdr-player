namespace Marquee.Core.Display;

/// <summary>Reads and switches the Windows HDR setting of a display. Implementations never throw.</summary>
public interface IHdrDisplay
{
    /// <summary>The target showing most of the window, or null when it cannot be found.</summary>
    DisplayTarget? TargetForWindow(IntPtr hwnd);

    bool IsHdrSupported(DisplayTarget t);

    bool IsHdrEnabled(DisplayTarget t);

    /// <summary>Switches HDR on or off. Returns false with a reason in <paramref name="error"/> when Windows refuses.</summary>
    bool TrySetHdrEnabled(DisplayTarget t, bool enabled, out string? error);
}
