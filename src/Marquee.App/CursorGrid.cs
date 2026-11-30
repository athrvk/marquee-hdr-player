using Microsoft.UI.Input;
using Microsoft.UI.Xaml.Controls;

namespace Marquee.App;

/// <summary>
/// The window's root grid, which can hide the mouse cursor over itself (and so over the window only), never system-wide:
/// <c>ProtectedCursor</c> is only settable from a subclass. Hidden is a system arrow cursor that was disposed after being
/// set: WinUI then draws no cursor over the element. Shown is a fresh arrow. UI thread only.
/// </summary>
public partial class CursorGrid : Grid
{
    bool _hidden;

    public bool IsCursorVisible => !_hidden;

    public void SetCursorVisible(bool visible)
    {
        if (visible != _hidden) return; // no change
        _hidden = !visible;
        var cursor = InputSystemCursor.Create(InputSystemCursorShape.Arrow);
        ProtectedCursor = cursor;
        if (!visible) cursor.Dispose();
    }
}
