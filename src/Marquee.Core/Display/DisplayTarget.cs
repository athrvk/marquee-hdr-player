namespace Marquee.Core.Display;

/// <summary>
/// One display target (monitor output) as Windows' display configuration names it: the adapter LUID packed as
/// <c>((long)HighPart &lt;&lt; 32) | LowPart</c>, plus the target id. LUIDs are only stable until the next reboot.
/// </summary>
public readonly record struct DisplayTarget(long AdapterLuid, uint TargetId)
{
    public override string ToString() => $"{AdapterLuid:X16}/{TargetId}";
}
