using System.Globalization;
using Marquee.Core.Demux;
using Marquee.Core.Tracks;
using Marquee.Core.Video;

namespace Marquee.Core.Screen;

/// <summary>One label on the info card. <see cref="OpensPanel"/> is true for the chip that opens the track panel.</summary>
public sealed record Chip(string Text, bool OpensPanel);

/// <summary>Pure text for the info card: chips (resolution, picture, audio, language) and the time labels.</summary>
public static class CardModel
{
    private const int TransferPq = 16;  // AVCOL_TRC_SMPTE2084
    private const int TransferHlg = 18; // AVCOL_TRC_ARIB_STD_B67

    public static IReadOnlyList<Chip> Chips(StreamInfo? video, bool dolbyVisionInstalled, AudioTrack? audio, SubtitleTrack? subtitle)
    {
        var chips = new List<Chip>();

        var resolution = Resolution(video);
        if (resolution is not null) chips.Add(new Chip(resolution, false));

        var picture = Picture(video, dolbyVisionInstalled);
        if (picture is not null) chips.Add(new Chip(picture, false));

        var sound = audio is null ? null : Sound(audio);
        if (sound is not null) chips.Add(new Chip(sound, false));

        var language = LanguageTag.Primary(audio?.Language)?.ToUpperInvariant();
        var text = (language, subtitle) switch
        {
            (not null, not null) => language + " · CC",
            (not null, null) => language,
            (null, not null) => "CC",
            _ => null,
        };
        if (text is not null) chips.Add(new Chip(text, true));

        return chips;
    }

    /// <summary>The industry label for the coded width, so letterboxed (scope) films classify right. Unknown size: no chip.</summary>
    private static string? Resolution(StreamInfo? video) => video?.Width switch
    {
        null or <= 0 => null,
        >= 7680 => "8K",
        >= 3200 => "4K",
        >= 2048 => "2K",
        >= 1280 => "HD",
        _ => "SD",
    };

    private static string? Picture(StreamInfo? video, bool dolbyVisionInstalled)
    {
        if (video is null) return null;
        if (DolbyVisionSupport.PresentsAsDolbyVision(video.Dovi, dolbyVisionInstalled)) return "DOLBY VISION";
        return video.ColorTransfer switch
        {
            TransferPq => "HDR10",
            TransferHlg => "HLG",
            _ => null,
        };
    }

    private static string? Sound(AudioTrack audio)
    {
        if (audio.PlaysObjects) return "ATMOS";
        return audio.Channels switch
        {
            8 => "7.1",
            6 => "5.1",
            1 or 2 => "STEREO", // 0 is an unknown layout: no chip rather than a guess
            _ => null,
        };
    }

    /// <summary>Elapsed time. The format follows the total; with an unknown total it follows the position.</summary>
    public static string Elapsed(TimeSpan position, TimeSpan total) =>
        Format(position, total > TimeSpan.Zero ? total : position);

    /// <summary>Time left as "−h:mm:ss" (floor(total) − floor(position)), or null when the total is unknown.</summary>
    public static string? Remaining(TimeSpan position, TimeSpan total)
    {
        if (total <= TimeSpan.Zero) return null;
        var left = Math.Max(0, Whole(total) - Whole(position));
        return "−" + Format(TimeSpan.FromSeconds(left), total);
    }

    public static string? Total(TimeSpan total) => total <= TimeSpan.Zero ? null : Format(total, total);

    private static long Whole(TimeSpan t) => (long)Math.Floor(t.TotalSeconds);

    private static string Format(TimeSpan t, TimeSpan formatBy)
    {
        var s = Math.Max(0, Whole(t));
        var inv = CultureInfo.InvariantCulture;
        var h = s / 3600;
        var m = s / 60 % 60;
        var sec = s % 60;
        return Whole(formatBy) >= 3600
            ? string.Create(inv, $"{h}:{m:00}:{sec:00}")
            : string.Create(inv, $"{s / 60}:{sec:00}");
    }
}
