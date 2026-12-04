using Marquee.Core.Demux;
using Marquee.Core.Tracks;

namespace Marquee.Core.Stats;

/// <summary>Whether the audio offset has reached the sound: <see cref="Applied"/>, or one of the waits (M9).</summary>
public enum AudioSyncState
{
    /// <summary>In effect.</summary>
    Applied,
    /// <summary>Wanted, and a resync or the settle is on its way.</summary>
    Applying,
    /// <summary>Paused: the resync is issued at Play.</summary>
    OnPlay,
    /// <summary>The resync is not coming (the offset applies at the next seek), e.g. the check found no target.</summary>
    NextSeek,
    /// <summary>The source can't seek: the offset applies from the next item.</summary>
    NextItem,
}

/// <summary>
/// The Sync row's inputs (M9). <see cref="Audio"/> is the wanted audio offset, null with no video or no audio;
/// <see cref="Subtitle"/> is the shown track's offset, null when subtitles are off.
/// </summary>
public sealed record SyncStats(TimeSpan? Audio, AudioSyncState AudioState, TimeSpan? Subtitle);

/// <summary>The Chapter row's input (M9): the current chapter's 1-based number, the count and its title.</summary>
public sealed record ChapterStats(int Number, int Count, string Title);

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
    int Seeks,
    SyncStats? Sync = null,
    ChapterStats? Chapter = null);
