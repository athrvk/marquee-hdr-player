using System.Runtime.InteropServices;

namespace Marquee.Core.Launch;

/// <summary>Tells Explorer that file associations changed so the new registration is picked up.</summary>
public static class ShellNotify
{
    private const int SHCNE_ASSOCCHANGED = 0x08000000;
    private const uint SHCNF_IDLIST = 0x0000;

    [DllImport("shell32.dll")]
    private static extern void SHChangeNotify(int wEventId, uint uFlags, nint dwItem1, nint dwItem2);

    public static void AssociationsChanged() => SHChangeNotify(SHCNE_ASSOCCHANGED, SHCNF_IDLIST, 0, 0);
}
