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
