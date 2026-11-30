using Marquee.Core.Demux;

namespace Marquee.Core.Tests.Tracks;

/// <summary>Builds <see cref="StreamInfo"/> values directly; no ffmpeg involved.</summary>
internal static class TrackTestData
{
    public static StreamInfo Aud(int index, string? lang, string codec = "ac3", int channels = 6, int profile = 0,
        bool isDefault = false, bool commentary = false, bool visualImpaired = false, string? title = null, long bitRate = 640_000) =>
        Make(index, StreamKind.Audio, codec, lang, title, isDefault, false, commentary, false, visualImpaired, channels, bitRate, profile);

    public static StreamInfo Sub(int index, string? lang, string codec = "subrip", bool forced = false, bool sdh = false,
        bool isDefault = false, string? title = null) =>
        Make(index, StreamKind.Subtitle, codec, lang, title, isDefault, forced, false, sdh, false, 0, 0, 0);

    private static StreamInfo Make(int index, StreamKind kind, string codec, string? lang, string? title, bool isDefault,
        bool forced, bool commentary, bool hearingImpaired, bool visualImpaired, int channels, long bitRate, int profile) =>
        new(index, kind, codec, lang, title, isDefault, forced, commentary, hearingImpaired, visualImpaired, channels, 0, 48000,
            bitRate, profile, 0, 0, 0, 0, 0, 0, 0, [], null);
}
