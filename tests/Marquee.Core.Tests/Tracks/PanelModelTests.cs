using Marquee.Core.IO;
using Marquee.Core.Playback;
using Marquee.Core.Tests.Fixtures;
using Marquee.Core.Tests.Playback;
using Marquee.Core.Tracks;
using static Marquee.Core.Tracks.PanelModel;

namespace Marquee.Core.Tests.Tracks;

/// <summary>
/// The audio and subtitles panel's rows, from the catalog a real <see cref="MarqueeSource"/> exposes.
/// <see cref="SyntheticClips.MultiLanguageMkv"/>: audio 1 rus AC-3 2 ch, 2 rus AC-3 6 ch, 3 eng E-AC-3 6 ch, 4 eng AAC 2 ch
/// commentary; subtitles 5 eng, 6 eng SDH, 7 eng forced (ASS), 8 rus.
/// </summary>
public class PanelModelTests
{
    private const int EngSurround = 3, RusStereo = 1, EngForced = 7;

    /// <summary>No Dolby decoder: every audio track of the multi-language clip is playable (AC-3 and E-AC-3 through FFmpeg).</summary>
    private static readonly PlaybackEnvironment English = new(false, false, "en");

    private static MarqueeSource Open(string path, bool seekable = true)
    {
        IByteSource source = new FileByteSource(path);
        if (!seekable) source = new NonSeekableSource(source);
        return GuardedOpen.Open(source, English);
    }

    private static PanelRow[] Section(IReadOnlyList<PanelRow> rows, string section) => rows.Where(r => r.Section == section).ToArray();

    [FfmpegFact]
    public void Multi_language_file_lists_four_audio_rows_then_off_and_four_subtitle_rows_ticked_as_selected()
    {
        using var source = Open(SyntheticClips.MultiLanguageMkv());
        var catalog = source.Tracks;
        var selection = new TrackSelection(catalog, "en", source.SelectedAudio);

        var rows = Rows(catalog, selection, canSwitchAudio: true);

        Assert.Equal([AudioSection, AudioSection, AudioSection, AudioSection,
            SubtitlesSection, SubtitlesSection, SubtitlesSection, SubtitlesSection, SubtitlesSection], rows.Select(r => r.Section));
        Assert.All(rows, r => Assert.True(r.Enabled));
        var audio = Section(rows, AudioSection);
        Assert.Equal(catalog.Audio.Select(a => a.Label), audio.Select(r => r.Label));
        Assert.Equal(catalog.Audio, audio.Select(r => r.Choice));
        Assert.Equal([EngSurround], audio.Where(r => r.Ticked).Select(r => ((AudioTrack)r.Choice!).StreamIndex));
        Assert.Equal("English · Dolby Digital Plus 5.1", audio.Single(r => r.Ticked).Label);

        var subs = Section(rows, SubtitlesSection);
        Assert.Equal(OffLabel, subs[0].Label);
        Assert.Null(subs[0].Choice);
        Assert.Equal(catalog.Subtitles.Select(s => s.Label), subs.Skip(1).Select(r => r.Label));
        Assert.Equal(catalog.Subtitles, subs.Skip(1).Select(r => r.Choice));
        // English audio for an English user: only the forced English track.
        Assert.Equal([EngForced], subs.Where(r => r.Ticked).Select(r => ((SubtitleTrack)r.Choice!).StreamIndex));
        Assert.Equal(2, InitialFocus(rows)); // the ticked audio row

        // The ticks follow the selection: Off, then Russian audio (the explicit Off sticks).
        selection.PickSubtitle(null);
        selection.PickAudio(catalog.Audio.Single(a => a.StreamIndex == RusStereo));
        rows = Rows(catalog, selection, canSwitchAudio: true);
        Assert.Equal([0, 4], rows.Select((r, i) => (r, i)).Where(x => x.r.Ticked).Select(x => x.i));
        Assert.Equal(0, InitialFocus(rows));
    }

    [FfmpegFact]
    public void Audio_rows_are_listed_but_disabled_while_audio_cannot_switch_and_focus_skips_them()
    {
        using var source = Open(SyntheticClips.MultiLanguageMkv());
        var selection = new TrackSelection(source.Tracks, "en", source.SelectedAudio);

        var rows = Rows(source.Tracks, selection, canSwitchAudio: false);

        var audio = Section(rows, AudioSection);
        Assert.Equal(4, audio.Length);
        Assert.All(audio, r => Assert.False(r.Enabled));
        Assert.Single(audio, r => r.Ticked); // the tick still shows the current track
        Assert.All(Section(rows, SubtitlesSection), r => Assert.True(r.Enabled));
        Assert.Equal(7, InitialFocus(rows)); // the ticked subtitle row (Off is 4, the forced track 7)
        Assert.Equal(4, MoveFocus(4, -1, rows)); // Off is the first row focus can reach
        Assert.Equal(4, MoveFocus(5, -10, rows));
    }

    [FfmpegFact]
    public void Source_that_cannot_seek_gives_exactly_one_audio_row_and_subtitles_still_switch()
    {
        using var source = Open(SyntheticClips.MultiLanguageMkv(), seekable: false);
        Assert.False(source.Mss.CanSeek);
        var selection = new TrackSelection(source.Tracks, "en", source.SelectedAudio);

        var rows = Rows(source.Tracks, selection, canSwitchAudio: source.Mss.CanSeek);

        var audio = Assert.Single(Section(rows, AudioSection));
        Assert.True(audio.Ticked);
        Assert.Equal(EngSurround, ((AudioTrack)audio.Choice!).StreamIndex);
        var subs = Section(rows, SubtitlesSection);
        Assert.Equal(5, subs.Length);
        Assert.All(subs, r => Assert.True(r.Enabled));
    }

    [FfmpegFact]
    public void Picture_only_subtitles_are_choices()
    {
        using var source = Open(SyntheticClips.PgsOnlyMkv());
        Assert.Single(source.Tracks.Subtitles);
        Assert.Equal(0, source.Tracks.UnsupportedSubtitleCount);
        var selection = new TrackSelection(source.Tracks, "en", source.SelectedAudio);

        var rows = Rows(source.Tracks, selection, canSwitchAudio: true);

        Assert.Single(Section(rows, AudioSection));
        var subs = Section(rows, SubtitlesSection);
        Assert.Equal(2, subs.Length);
        Assert.Equal(new PanelRow(SubtitlesSection, OffLabel, true, true, null), subs[0]);
        Assert.True(subs[1].Enabled);
        Assert.True(Assert.IsType<SubtitleTrack>(subs[1].Choice).IsPicture);
        Assert.Equal(rows.Count - 1, MoveFocus(rows.Count - 2, +1, rows));
    }

    [Fact]
    public void Only_unsupported_formats_give_off_and_the_muted_row()
    {
        var catalog = TrackCatalog.From([TrackTestData.Sub(1, "eng", "dvb_subtitle")], false);
        Assert.Empty(catalog.Subtitles);
        var rows = Rows(catalog, new TrackSelection(catalog, "en", null), canSwitchAudio: true);

        Assert.Equal(
            [new PanelRow(SubtitlesSection, OffLabel, true, true, null),
             new PanelRow(SubtitlesSection, UnsupportedSubtitlesLabel, false, false, null)],
            rows);
        Assert.Equal(0, InitialFocus(rows));
        Assert.Equal(0, MoveFocus(0, +1, rows));
    }

    [FfmpegFact]
    public void File_without_audio_has_no_audio_section_and_nothing_throws()
    {
        using var source = Open(SyntheticClips.HevcOnlyMkv());
        Assert.Null(source.SelectedAudio);
        var selection = new TrackSelection(source.Tracks, "en", source.SelectedAudio);

        var rows = Rows(source.Tracks, selection, canSwitchAudio: true);

        Assert.Equal([new PanelRow(SubtitlesSection, OffLabel, true, true, null)], rows);
        Assert.Equal(0, InitialFocus(rows));
        Assert.Equal(0, MoveFocus(0, +1, rows));
        Assert.Equal(0, MoveFocus(0, -1, rows));
    }

    private static PanelRow Row(bool enabled) => new(SubtitlesSection, enabled ? "on" : "off", false, enabled, null);

    [Fact]
    public void Move_focus_skips_disabled_rows_and_clamps_at_both_ends()
    {
        PanelRow[] rows = [Row(false), Row(true), Row(false), Row(false), Row(true), Row(true), Row(false)];

        Assert.Equal(4, MoveFocus(1, +1, rows));
        Assert.Equal(5, MoveFocus(4, +1, rows));
        Assert.Equal(5, MoveFocus(5, +1, rows)); // clamped: only a disabled row is below
        Assert.Equal(1, MoveFocus(4, -1, rows));
        Assert.Equal(1, MoveFocus(1, -1, rows)); // clamped: only a disabled row is above
        Assert.Equal(5, MoveFocus(1, +2, rows));
        Assert.Equal(5, MoveFocus(1, +9, rows));
        Assert.Equal(1, MoveFocus(5, -9, rows));
        Assert.Equal(4, MoveFocus(4, 0, rows));
        Assert.Equal(1, InitialFocus(rows)); // nothing ticked: the first enabled row
    }

    [Fact]
    public void Move_focus_with_no_enabled_rows_stays_put()
    {
        PanelRow[] rows = [Row(false), Row(false)];
        Assert.Equal(-1, InitialFocus(rows));
        Assert.Equal(-1, MoveFocus(-1, +1, rows));
        Assert.Equal(-1, MoveFocus(-1, -1, []));
        Assert.Equal(-1, InitialFocus([]));
    }
}
