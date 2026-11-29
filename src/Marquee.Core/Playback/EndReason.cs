namespace Marquee.Core.Playback;

/// <summary>Why the demuxer stopped delivering packets.</summary>
public enum EndReason
{
    /// <summary>The container ended normally. Queued samples may still be playing: use the player's MediaEnded for "finished".</summary>
    EndOfMedia,

    /// <summary>The byte source (or the demuxer on it) failed, e.g. the network gave up. Playback ends early.</summary>
    SourceFailed,
}
