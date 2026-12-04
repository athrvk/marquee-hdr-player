using System.Text.RegularExpressions;
using FFmpeg.AutoGen;
using Marquee.Core.Demux;

namespace Marquee.Core.Tracks;

public sealed record AudioTrack(
    int StreamIndex, string? Language, string Label, string CodecName, int Channels,
    bool IsAtmos, bool PlaysObjects, bool IsCommentary, bool IsDefault, long BitRate);

/// <summary>
/// A subtitle track: text or picture (<see cref="IsPicture"/>: PGS, VobSub), embedded or a file next to the video
/// (<see cref="IsFile"/>). <see cref="HasLanguageTag"/> is set for a file whose name has a language-like tag, recognised or not.
/// </summary>
public sealed record SubtitleTrack(
    int StreamIndex, string? Language, string Label, bool IsForced, bool IsSdh, bool IsDefault, bool IsFile = false,
    bool HasLanguageTag = false, bool IsPicture = false)
{
    /// <summary>A subtitle file with no language at all: no recognised language and no language-like tag (ruling 4).</summary>
    public bool IsUntaggedFile => IsFile && !HasLanguageTag && LanguageTag.Primary(Language) is null;
}

/// <summary>
/// The selectable tracks of one file. Text and picture (PGS, VobSub) subtitle tracks are listed; any other subtitle format
/// is only counted in <see cref="UnsupportedSubtitleCount"/>.
/// </summary>
public sealed record TrackCatalog(
    IReadOnlyList<AudioTrack> Audio, IReadOnlyList<SubtitleTrack> Subtitles, int UnsupportedSubtitleCount)
{
    public static readonly string[] PictureSubtitleCodecs = ["hdmv_pgs_subtitle", "dvd_subtitle"];

    private static readonly HashSet<string> TextSubtitleCodecs = new(StringComparer.OrdinalIgnoreCase)
    {
        "subrip", "srt", "ass", "ssa", "webvtt", "mov_text", "text",
    };

    private static readonly Regex CommentaryWord = Words("commentary");
    private static readonly Regex DescriptionWord = Words("description", "(?-i:AD)"); // "AD" in capitals only, not the word "ad"
    private static readonly Regex ForcedWord = Words("forced");
    private static readonly Regex SdhWord = Words("SDH", "CC", @"hearing\s+impaired");

    /// <summary>
    /// Any of the <paramref name="patterns"/> as a whole word, case-insensitive unless a pattern says otherwise. A word
    /// negated just before it ("Non-Forced", "non SDH", "(not forced)") doesn't count; the negation is local to that word.
    /// </summary>
    private static Regex Words(params string[] patterns) =>
        new($@"(?<!\bnon\s*-?\s*)(?<!\bnot\s+)\b(?:{string.Join("|", patterns)})\b",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    /// <summary>Lists every audio stream; the playable filter is applied later by MarqueeSource.</summary>
    public static TrackCatalog From(IReadOnlyList<StreamInfo> streams, bool dolbyDecoderPresent)
    {
        var audio = new List<(AudioTrack Track, string Title)>();
        var subs = new List<(SubtitleTrack Track, string Title)>();
        var unsupported = 0;

        foreach (var s in streams.OrderBy(x => x.Index))
        {
            if (s.DiscardedAtOpen) continue; // FFmpeg's own chapter track (MP4): chapters, not a subtitle track
            var title = s.Title ?? "";
            if (s.Kind == StreamKind.Audio)
            {
                var codec = s.CodecName ?? "";
                var eac3 = codec.Equals("eac3", StringComparison.OrdinalIgnoreCase);
                var truehd = codec.Equals("truehd", StringComparison.OrdinalIgnoreCase);
                var atmos = (eac3 && s.Profile == ffmpeg.AV_PROFILE_EAC3_DDP_ATMOS)
                    || (truehd && (s.Profile == ffmpeg.AV_PROFILE_TRUEHD_ATMOS
                        || title.Contains("Atmos", StringComparison.OrdinalIgnoreCase)));
                var objects = eac3 && atmos && dolbyDecoderPresent;
                var commentary = s.IsCommentary || CommentaryWord.IsMatch(title);
                var description = s.IsVisualImpaired || DescriptionWord.IsMatch(title);
                var label = $"{LanguageTag.DisplayName(s.Language)} · {AudioFormat(codec, s.Channels, atmos, eac3)}";
                if (commentary) label += " · Commentary";
                else if (description) label += " · Description";
                audio.Add((new AudioTrack(s.Index, s.Language, label, codec, s.Channels, atmos, objects,
                    commentary || description, s.IsDefault, s.BitRate), title));
            }
            else if (s.Kind == StreamKind.Subtitle)
            {
                var picture = PictureSubtitleCodecs.Contains(s.CodecName ?? "", StringComparer.OrdinalIgnoreCase);
                if (!picture && !TextSubtitleCodecs.Contains(s.CodecName ?? "")) { unsupported++; continue; }
                var forced = s.IsForced || ForcedWord.IsMatch(title);
                var sdh = s.IsHearingImpaired || SdhWord.IsMatch(title);
                var label = LanguageTag.DisplayName(s.Language);
                if (forced) label += " (Forced)";
                else if (sdh) label += " (SDH)";
                subs.Add((new SubtitleTrack(s.Index, s.Language, label, forced, sdh, s.IsDefault, IsPicture: picture), title));
            }
        }

        var audioTracks = Disambiguate(audio, (t, l) => t with { Label = l }, t => t.Label);
        var subTracks = Disambiguate(subs, (t, l) => t with { Label = l }, t => t.Label);
        return new TrackCatalog(audioTracks, subTracks, unsupported);
    }

    /// <summary>A subtitle file next to the video as a track: stream index 1000 + <paramref name="ordinal"/>, never the default.</summary>
    public static SubtitleTrack FileTrack(Marquee.Core.Subtitles.SidecarFile file, int ordinal) =>
        new(1000 + ordinal, file.Language, file.Label, file.IsForced, file.IsSdh, false, true,
            file.HasLanguageTag || LanguageTag.Primary(file.Language) is not null);

    /// <summary>The same catalog with subtitle file tracks listed after the embedded ones.</summary>
    public TrackCatalog WithFiles(IReadOnlyList<SubtitleTrack> files) =>
        this with { Subtitles = [.. Subtitles, .. files] };

    private static string Channels(int ch) => ch switch { 6 => "5.1", 8 => "7.1", _ => $"{ch}.0" };

    private static string AudioFormat(string codec, int ch, bool atmos, bool eac3)
    {
        if (atmos) return "Dolby Atmos";
        var c = Channels(ch);
        if (eac3) return $"Dolby Digital Plus {c}";
        return codec.ToLowerInvariant() switch
        {
            "ac3" => $"Dolby Digital {c}",
            "truehd" => $"TrueHD {c}",
            "dts" => $"DTS {c}",
            "aac" => $"AAC {c}",
            "flac" => $"FLAC {c}",
            "opus" => $"Opus {c}",
            _ => $"{codec} {c}",
        };
    }

    /// <summary>When labels in one list collide: append the title if the titles differ, else the stream-order number.</summary>
    private static IReadOnlyList<T> Disambiguate<T>(
        List<(T Track, string Title)> items, Func<T, string, T> relabel, Func<T, string> label)
    {
        var result = items.Select(i => i.Track).ToArray();
        foreach (var group in items.Select((it, pos) => (it, pos)).GroupBy(x => label(x.it.Track)).Where(g => g.Count() > 1))
        {
            var members = group.ToList();
            var titles = members.Select(m => m.it.Title).ToList();
            var distinctTitles = titles.All(t => t.Length > 0) && titles.Distinct(StringComparer.Ordinal).Count() == titles.Count;
            for (var n = 0; n < members.Count; n++)
            {
                var (it, pos) = members[n];
                result[pos] = relabel(it.Track, distinctTitles
                    ? $"{label(it.Track)} · {it.Title}"
                    : $"{label(it.Track)} · #{n + 1}");
            }
        }
        return result;
    }
}
