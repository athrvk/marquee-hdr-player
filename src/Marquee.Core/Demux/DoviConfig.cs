namespace Marquee.Core.Demux;

/// <summary>Dolby Vision decoder configuration record (from AV_PKT_DATA_DOVI_CONF side data).</summary>
public sealed record DoviConfig(int Profile, int Level, int BlCompatibilityId, bool RpuPresent, bool ElPresent);
