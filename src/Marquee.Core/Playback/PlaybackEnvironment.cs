using Marquee.Core.Audio;
using Marquee.Core.Video;

namespace Marquee.Core.Playback;

/// <summary>What this machine can do for playback: Dolby Vision tags, and Windows decoding Dolby audio itself.</summary>
public sealed record PlaybackEnvironment(bool DolbyVisionInstalled, bool DolbyDecoderPresent)
{
    /// <summary>Probes the machine. Never throws: a failed probe counts as "not available".</summary>
    public static async Task<PlaybackEnvironment> DetectAsync() =>
        new(DolbyVisionSupport.IsInstalled(), await DolbyDecoderProbe.IsPresentAsync().ConfigureAwait(false));
}
