namespace Marquee.Core.Tracks;

public static class TrackRanking
{
    /// <summary>
    /// Best first. Lexicographic over: language (binding rule 1: tracks in the user's language first; untagged tracks are
    /// neutral, so they don't match, and they're kept with the rest only when nothing matches), then main before
    /// commentary/description, then objects, Atmos, channels, bitrate, default flag, lowest index.
    /// Nothing is removed: the panel still lists every track.
    /// </summary>
    public static IReadOnlyList<AudioTrack> RankAudio(IReadOnlyList<AudioTrack> audio, string userLanguage)
    {
        var anyMatch = audio.Any(a => LanguageTag.Same(a.Language, userLanguage));
        return audio
            .OrderBy(a => anyMatch && !LanguageTag.Same(a.Language, userLanguage) ? 1 : 0)
            .ThenBy(a => a.IsCommentary ? 1 : 0)
            .ThenByDescending(a => a.PlaysObjects)
            .ThenByDescending(a => a.IsAtmos)
            .ThenByDescending(a => a.Channels)
            .ThenByDescending(a => a.BitRate)
            .ThenByDescending(a => a.IsDefault)
            .ThenBy(a => a.StreamIndex)
            .ToList();
    }

    /// <summary>
    /// Own-language audio (untagged counts as own): subtitles off, except a forced track in the user's language.
    /// Otherwise a track in the user's language, regular over SDH, never forced-only; none means off. At equal rank
    /// a text track comes before a picture track.
    /// </summary>
    public static SubtitleTrack? PickSubtitle(AudioTrack? chosenAudio, IReadOnlyList<SubtitleTrack> subs, string userLanguage)
    {
        // An untagged subtitle file counts as the user's language (ruling 4); an untagged embedded track stays neutral, and so
        // does a file tagged with a language that isn't recognised ("Film.qq-ZZ.srt" is tagged, not untagged).
        var mine = subs.Where(s => LanguageTag.Same(s.Language, userLanguage) || s.IsUntaggedFile).ToList();
        var audioIsOwn = chosenAudio is null
            || LanguageTag.Primary(chosenAudio.Language) is null
            || LanguageTag.Same(chosenAudio.Language, userLanguage);

        if (audioIsOwn)
            return mine.Where(s => s.IsForced).OrderBy(s => s.IsFile ? 1 : 0).ThenBy(s => s.IsPicture ? 1 : 0).ThenByDescending(s => s.IsDefault).ThenBy(s => s.StreamIndex).FirstOrDefault();

        return mine.Where(s => !s.IsForced)
            .OrderBy(s => s.IsSdh ? 1 : 0).ThenBy(s => s.IsFile ? 1 : 0).ThenBy(s => s.IsPicture ? 1 : 0).ThenByDescending(s => s.IsDefault).ThenBy(s => s.StreamIndex)
            .FirstOrDefault();
    }
}
