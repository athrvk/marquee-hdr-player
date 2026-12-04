using System.Globalization;
using Marquee.Core.Sync;
using Marquee.Core.Tracks;

namespace Marquee.Core.Screen;

/// <summary>Pure text for the brief on-screen notices.</summary>
public static class Notices
{
    public const string NoSubtitles = "No subtitles";
    public const string Muted = "Muted";

    /// <summary>A J / K press on an item with no video lane: audio sync has nothing to move (design M9 "The model").</summary>
    public const string NoVideoToSync = "No video to sync audio to";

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

    /// <summary>
    /// "Audio −150 ms", with " (limit)" at a bound, and " · from the next item" when the offset can't be applied to this item
    /// (it can't seek, so the resync waits for the next open).
    /// </summary>
    public static string AudioOffset(OffsetStep step, bool fromNextItem) =>
        "Audio " + SyncText.AudioDisplay(step.Value) + (step.AtLimit ? " (limit)" : "") + (fromNextItem ? " · from the next item" : "");

    /// <summary>
    /// "Subtitles −0.5 s", with " (limit)" at a bound. The built-in tracks' earliest bound, −1 s, reads "(limit for built-in
    /// subtitles)": a subtitle file can go further, so the user knows to load one.
    /// </summary>
    public static string SubtitleOffset(OffsetStep step, bool isFile) =>
        "Subtitles " + SyncText.SubtitleDisplay(step.Value)
        + (!step.AtLimit ? ""
            : !isFile && step.Value == SyncOffsets.SubtitleBuiltInEarliest ? " (limit for built-in subtitles)"
            : " (limit)");

    /// <summary>A chapter jump (Next) on the last chapter: nothing seeks.</summary>
    public const string LastChapter = "Last chapter";

    /// <summary>"Chapter 4 / 12 · The Harbour": the chapter a jump went to.</summary>
    public static string Chapter(Marquee.Core.Chapters.Chapter chapter, int count) =>
        string.Create(CultureInfo.InvariantCulture, $"Chapter {chapter.Number} / {count} · {chapter.Title}");

    /// <summary>Volume 0..1 as a whole percent, halves rounding away from zero.</summary>
    public static string Volume(double volume) =>
        string.Create(CultureInfo.InvariantCulture, $"Volume {Math.Round(volume * 100, MidpointRounding.AwayFromZero):0}%");
}
