namespace Marquee.Core.Tracks;

/// <summary>
/// One row of the audio and subtitles panel. <see cref="Choice"/> is the <see cref="AudioTrack"/> or
/// <see cref="SubtitleTrack"/> a pick selects; null on the subtitles' Off row (a pick means Off) and on the disabled
/// unsupported-formats row.
/// </summary>
public sealed record PanelRow(string Section, string Label, bool Ticked, bool Enabled, object? Choice);

/// <summary>
/// What the audio and subtitles panel lists, and how focus moves through it. Pure: the app draws the rows and does the picks.
/// </summary>
public static class PanelModel
{
    public const string AudioSection = "AUDIO";
    public const string SubtitlesSection = "SUBTITLES";
    public const string OffLabel = "Off";
    public const string UnsupportedSubtitlesLabel = "Some subtitle formats aren't supported";

    /// <summary>
    /// AUDIO rows first, one per track of the catalog (a source that can't seek lists only its selected track), then
    /// SUBTITLES: Off, one row per subtitle track (text and picture), and, when there are no listed tracks but there
    /// are unsupported-format ones, a disabled "Some subtitle formats aren't supported" row. The tick is on the
    /// selection's audio track and on its subtitle track (Off when none). A file without audio has no AUDIO section.
    /// </summary>
    /// <param name="canSwitchAudio">
    /// False while an audio pick can't be acted on (the source can't seek, playback hasn't started yet, or a switch is in
    /// flight): the audio rows are still listed, with the tick, but disabled.
    /// </param>
    public static IReadOnlyList<PanelRow> Rows(TrackCatalog catalog, TrackSelection selection, bool canSwitchAudio)
    {
        var rows = new List<PanelRow>(catalog.Audio.Count + catalog.Subtitles.Count + 2);
        foreach (var a in catalog.Audio)
            rows.Add(new PanelRow(AudioSection, a.Label, selection.Audio?.StreamIndex == a.StreamIndex, canSwitchAudio, a));

        rows.Add(new PanelRow(SubtitlesSection, OffLabel, selection.Subtitle is null, true, null));
        foreach (var s in catalog.Subtitles)
            rows.Add(new PanelRow(SubtitlesSection, s.Label, selection.Subtitle?.StreamIndex == s.StreamIndex, true, s));
        if (catalog.Subtitles.Count == 0 && catalog.UnsupportedSubtitleCount > 0)
            rows.Add(new PanelRow(SubtitlesSection, UnsupportedSubtitlesLabel, false, false, null));
        return rows;
    }

    /// <summary>
    /// Moves focus by <paramref name="delta"/> enabled rows (up for negative), skipping disabled ones. At either end it stays
    /// on the last enabled row it reached; with no enabled row that way it stays at <paramref name="current"/>.
    /// </summary>
    public static int MoveFocus(int current, int delta, IReadOnlyList<PanelRow> rows)
    {
        int step = Math.Sign(delta), focus = current;
        for (int moved = 0; moved < Math.Abs(delta); moved++)
        {
            int next = focus + step;
            while (next >= 0 && next < rows.Count && !rows[next].Enabled) next += step;
            if (next < 0 || next >= rows.Count) break;
            focus = next;
        }
        return focus;
    }

    /// <summary>Where focus starts when the panel opens: the first ticked enabled row, else the first enabled row, else -1.</summary>
    public static int InitialFocus(IReadOnlyList<PanelRow> rows)
    {
        for (int i = 0; i < rows.Count; i++)
            if (rows[i] is { Ticked: true, Enabled: true }) return i;
        return MoveFocus(-1, 1, rows);
    }
}
