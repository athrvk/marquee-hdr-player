using System.Globalization;

namespace Marquee.Core.Subtitles;

/// <summary>What a cue id says: its track, its start, whether it came without a duration, and (picture cues) its event.</summary>
public readonly record struct CueIdInfo(int StreamIndex, TimeSpan Start, bool OpenEnded, long? PictureId, bool IsClear);

/// <summary>
/// The id a cue carries on its Media Foundation track: <c>{stream}:{startTicks}:{serial}</c>, then <c>:pic{id}</c> or
/// <c>:clear{id}</c> for a picture cue, then <c>:open</c> when the cue came without a duration (the next cue on its track
/// replaces it). Media Foundation hands the id back on enter and exit, so it carries everything the router needs. Numbers are
/// written in the invariant culture.
/// </summary>
public static class CueId
{
    /// <summary>Ends the id of a cue that came without a duration.</summary>
    public const string OpenEndedMark = ":open";

    private const string Open = "open", Pic = "pic", Clear = "clear";

    /// <summary>The cue's id. <paramref name="serial"/> makes it unique (two cues may share a track and a start).</summary>
    public static string Format(SubtitleCue cue, int serial)
    {
        var picture = cue.PictureId is { } id
            ? string.Create(CultureInfo.InvariantCulture, $":{(cue.IsClear ? Clear : Pic)}{id}")
            : "";
        return string.Create(CultureInfo.InvariantCulture,
            $"{cue.StreamIndex}:{cue.Start.Ticks}:{serial}{picture}{(cue.OpenEnded ? OpenEndedMark : "")}");
    }

    /// <summary>What an id made by <see cref="Format"/> says, or null for anything not in that form. Never throws.</summary>
    public static CueIdInfo? Parse(string id)
    {
        if (string.IsNullOrEmpty(id)) return null;
        var parts = id.Split(':');
        if (parts.Length is < 3 or > 5) return null;
        if (!int.TryParse(parts[0], NumberStyles.None, CultureInfo.InvariantCulture, out int stream)) return null;
        if (!long.TryParse(parts[1], NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out long ticks)) return null;
        if (!int.TryParse(parts[2], NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out _)) return null;

        int next = 3;
        long? pictureId = null;
        bool clear = false;
        if (next < parts.Length && parts[next] != Open)
        {
            if (TryPicture(parts[next], Pic, out long p)) pictureId = p;
            else if (TryPicture(parts[next], Clear, out long c)) { pictureId = c; clear = true; }
            else return null;
            next++;
        }
        bool open = false;
        if (next < parts.Length)
        {
            if (parts[next] != Open) return null;
            open = true;
            next++;
        }
        if (next != parts.Length) return null;
        return new CueIdInfo(stream, TimeSpan.FromTicks(ticks), open, pictureId, clear);
    }

    private static bool TryPicture(string part, string prefix, out long id)
    {
        id = 0;
        return part.StartsWith(prefix, StringComparison.Ordinal)
            && long.TryParse(part.AsSpan(prefix.Length), NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out id);
    }
}
