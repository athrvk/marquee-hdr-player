using Marquee.Core.Demux;
using Marquee.Core.Tracks;

namespace Marquee.Core.Stats;

/// <summary>
/// One snapshot of everything the stats panel shows. Anything that can be unknown is nullable and reads as "—".
/// <see cref="SubtitleCodec"/> is the selected subtitle's codec name (null when subtitles are Off). <see cref="HdrOn"/> is
/// whether Windows HDR is on for the window's display: null until auto-HDR has prepared it for the item (or when there is
/// no display target).
/// </summary>
public sealed record StatsInput(
    string? Location,
    StreamInfo? Video,
    StreamInfo? Audio,
    AudioTrack? AudioTrack,
    bool AudioCompressed,
    bool DolbyDecoderPresent,
    string? DvCodecString,
    bool DvLayersDropped,
    bool DolbyVisionInstalled,
    bool? HdrOn,
    bool HdrSwitchedByMarquee,
    int ViewportWidth,
    int ViewportHeight,
    int VolumePercent,
    bool Muted,
    SubtitleTrack? Subtitle,
    string? SubtitleCodec,
    long? BytesDelivered,
    int? Retries,
    long? ReadAheadBuffered,
    long? ReadAheadCapacity,
    TimeSpan? VideoAhead,
    TimeSpan Position,
    TimeSpan? Duration,
    int Seeks);
