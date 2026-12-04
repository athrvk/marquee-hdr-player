using System.Globalization;

namespace Marquee.Core.Subtitles;

/// <summary>
/// What a cue id says: its track, its content start, whether it came without a duration, (picture cues) its event, and the
/// track's offset epoch it was placed in (0 before any re-time).
/// </summary>
public readonly record struct CueIdInfo(int StreamIndex, TimeSpan Start, bool OpenEnded, long? PictureId, bool IsClear, int Epoch = 0);

/// <summary>
/// The id a cue carries on its Media Foundation track: <c>{stream}:{startTicks}:{serial}</c>, then <c>:e{epoch}</c> once its
/// track has been re-timed (M9: the track's offset epoch, at least 1), then <c>:pic{id}</c> or <c>:clear{id}</c> for a picture
/// cue, then <c>:open</c> when the cue came without a duration (the next cue on its track replaces it). The start is the cue's
/// <b>content</b> start: before its track's subtitle offset and the clamp to the origin, so it can be negative. Media
/// Foundation hands the id back on enter and exit, so it carries everything the router needs. Numbers are written in the
/// invariant culture.
/// </summary>
public static class CueId
{
    /// <summary>Ends the id of a cue that came without a duration.</summary>
    public const string OpenEndedMark = ":open";

    private const string Open = "open", Pic = "pic", Clear = "clear", EpochPrefix = "e";

    /// <summary>
    /// The id of <paramref name="cue"/> (its content start: pass the raw cue, not its placement). <paramref name="serial"/>
    /// makes it unique (two cues may share a track and a start). <paramref name="epoch"/> 0 writes no epoch part, so the ids
    /// of a track never re-timed are the ones M8 wrote.
    /// </summary>
    public static string Format(SubtitleCue cue, int serial, int epoch = 0)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(epoch);
        var epochPart = epoch > 0 ? string.Create(CultureInfo.InvariantCulture, $":{EpochPrefix}{epoch}") : "";
        var picture = cue.PictureId is { } id
            ? string.Create(CultureInfo.InvariantCulture, $":{(cue.IsClear ? Clear : Pic)}{id}")
            : "";
        return string.Create(CultureInfo.InvariantCulture,
            $"{cue.StreamIndex}:{cue.Start.Ticks}:{serial}{epochPart}{picture}{(cue.OpenEnded ? OpenEndedMark : "")}");
    }

    /// <summary>What an id made by <see cref="Format"/> says, or null for anything not in that form. Never throws.</summary>
    public static CueIdInfo? Parse(string id)
    {
        if (string.IsNullOrEmpty(id)) return null;
        var parts = id.Split(':');
        if (parts.Length is < 3 or > 6) return null;
        if (!int.TryParse(parts[0], NumberStyles.None, CultureInfo.InvariantCulture, out int stream)) return null;
        if (!long.TryParse(parts[1], NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out long ticks)) return null;
        if (!int.TryParse(parts[2], NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out _)) return null;

        int next = 3;
        int epoch = 0;
        if (next < parts.Length && TryEpoch(parts[next], out int e))
        {
            epoch = e;
            next++;
        }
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
        return new CueIdInfo(stream, TimeSpan.FromTicks(ticks), open, pictureId, clear, epoch);
    }

    // "e" and a whole number of at least 1, digits only.
    private static bool TryEpoch(string part, out int epoch)
    {
        epoch = 0;
        return part.StartsWith(EpochPrefix, StringComparison.Ordinal)
            && int.TryParse(part.AsSpan(EpochPrefix.Length), NumberStyles.None, CultureInfo.InvariantCulture, out epoch)
            && epoch >= 1;
    }

    private static bool TryPicture(string part, string prefix, out long id)
    {
        id = 0;
        return part.StartsWith(prefix, StringComparison.Ordinal)
            && long.TryParse(part.AsSpan(prefix.Length), NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out id);
    }
}
