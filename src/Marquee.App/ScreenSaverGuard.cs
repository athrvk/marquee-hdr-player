using System.Runtime.InteropServices;

namespace Marquee.App;

/// <summary>
/// Subclasses the main window to swallow the screen saver and monitor-power system commands while the display is held awake:
/// <c>SetThreadExecutionState</c> does not stop a screen saver from running. UI thread only; the delegate is kept in a field
/// so it isn't collected while Windows holds its pointer.
/// </summary>
sealed class ScreenSaverGuard : IDisposable
{
    const uint WM_SYSCOMMAND = 0x0112;
    const nuint SC_SCREENSAVE = 0xF140, SC_MONITORPOWER = 0xF170;
    static readonly nuint SubclassId = 1;

    delegate nint SubclassProc(nint hWnd, uint msg, nuint wParam, nint lParam, nuint id, nuint data);

    [DllImport("comctl32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    static extern bool SetWindowSubclass(nint hWnd, SubclassProc proc, nuint id, nuint data);

    [DllImport("comctl32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    static extern bool RemoveWindowSubclass(nint hWnd, SubclassProc proc, nuint id);

    [DllImport("comctl32.dll")]
    static extern nint DefSubclassProc(nint hWnd, uint msg, nuint wParam, nint lParam);

    readonly nint _hwnd;
    readonly Func<bool> _shouldBlock;
    readonly SubclassProc _proc;
    bool _installed;

    public ScreenSaverGuard(nint hwnd, Func<bool> shouldBlock)
    {
        _hwnd = hwnd;
        _shouldBlock = shouldBlock;
        _proc = Proc;
        _installed = SetWindowSubclass(hwnd, _proc, SubclassId, 0);
    }

    nint Proc(nint hWnd, uint msg, nuint wParam, nint lParam, nuint id, nuint data)
    {
        if (msg == WM_SYSCOMMAND && (wParam & 0xFFF0) is SC_SCREENSAVE or SC_MONITORPOWER && _shouldBlock()) return 0;
        return DefSubclassProc(hWnd, msg, wParam, lParam);
    }

    public void Dispose()
    {
        if (!_installed) return;
        _installed = false;
        RemoveWindowSubclass(_hwnd, _proc, SubclassId);
    }
}
