using System.Globalization;
using Marquee.Core.Tracks;

namespace Marquee.Core.Screen;

/// <summary>Pure text for the brief on-screen notices.</summary>
public static class Notices
{
    public const string NoSubtitles = "No subtitles";
    public const string Muted = "Muted";

    /// <summary>A drop (or a picked item) with no file Marquee opens: nothing changes (design M6 "Opening a file").</summary>
    public const string CantOpenThatFile = "Marquee can't open that file";

    /// <summary>The menu's Copy debug info put the masked stats on the clipboard (design M7 "The menu").</summary>
    public const string DebugInfoCopied = "Debug info copied";

    /// <summary>
    /// E-AC-3 Atmos playing as PCM because Dolby's decoder is missing: how to get the objects. At most once per install
    /// (design M6 "Hardening").
    /// </summary>
    public const string DolbyDecoderHint = "Install Dolby's decoder for Atmos objects";

    /// <summary>
    /// Whether <see cref="DolbyDecoderHint"/> applies to the chosen <paramref name="audio"/>: E-AC-3 with Atmos, routed to
    /// PCM (no Dolby decoder), and not shown on this install yet.
    /// </summary>
    public static bool ShowsDolbyDecoderHint(AudioTrack? audio, bool dolbyDecoderPresent, bool alreadyShown) =>
        !alreadyShown && !dolbyDecoderPresent && audio is { IsAtmos: true }
        && audio.CodecName.Equals("eac3", StringComparison.OrdinalIgnoreCase);

    public static readonly TimeSpan ResumedLife = TimeSpan.FromSeconds(3);

    public static string Resumed(TimeSpan position, TimeSpan duration) =>
        $"Resumed from {CardModel.Elapsed(position, duration)} · Home to start over";

    public static string Audio(AudioTrack track, bool onlyTrack) =>
        "Audio · " + track.Label + (onlyTrack ? " (only track)" : "");

    public static string Subtitles(SubtitleTrack? track) =>
        "Subtitles · " + (track is null ? "Off" : track.Label);

    /// <summary>Volume 0..1 as a whole percent, halves rounding away from zero.</summary>
    public static string Volume(double volume) =>
        string.Create(CultureInfo.InvariantCulture, $"Volume {Math.Round(volume * 100, MidpointRounding.AwayFromZero):0}%");
}
