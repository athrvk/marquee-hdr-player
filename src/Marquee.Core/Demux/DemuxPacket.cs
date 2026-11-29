namespace Marquee.Core.Demux;

/// <summary>
/// One compressed packet. <see cref="Timestamp"/> is the PTS, or the DTS when the PTS is missing.
/// </summary>
public sealed record DemuxPacket(
    int StreamIndex,
    byte[] Data,
    TimeSpan Timestamp,
    TimeSpan? DecodeTimestamp,
    TimeSpan Duration,
    bool IsKeyframe);
