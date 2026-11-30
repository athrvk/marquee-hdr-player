namespace Marquee.Core.Tracks;

/// <summary>
/// The current audio and subtitle choice. Subtitles follow the audio (the subtitle rule re-runs on every audio switch)
/// until the user picks a subtitle track or Off; that pick then sticks.
/// </summary>
public sealed class TrackSelection
{
    private readonly TrackCatalog _catalog;
    private readonly string _userLanguage;

    public TrackSelection(TrackCatalog catalog, string userLanguage, AudioTrack? initialAudio)
    {
        _catalog = catalog;
        _userLanguage = userLanguage;
        Audio = initialAudio;
        Subtitle = TrackRanking.PickSubtitle(Audio, _catalog.Subtitles, _userLanguage);
        LastSubtitle = Subtitle;
    }

    /// <summary>
    /// Restores a carried choice (Retry) on a new open's catalog. The tracks are matched by stream index against
    /// <paramref name="catalog"/>, never kept as they are. Audio that's missing falls back to the ranked pick. An explicit
    /// subtitle choice sticks (Off included); a track that's missing, or a choice that wasn't explicit, falls back to the
    /// rule for the audio. <paramref name="lastSubtitle"/> (what C turns back on) carries over the same way.
    /// </summary>
    public TrackSelection(
        TrackCatalog catalog, string userLanguage, AudioTrack? audio, SubtitleTrack? subtitle, bool subtitleExplicit,
        SubtitleTrack? lastSubtitle = null)
    {
        _catalog = catalog;
        _userLanguage = userLanguage;
        Audio = (audio is null ? null : catalog.Audio.FirstOrDefault(a => a.StreamIndex == audio.StreamIndex))
            ?? TrackRanking.RankAudio(catalog.Audio, userLanguage).FirstOrDefault();
        var restored = subtitle is null ? null : catalog.Subtitles.FirstOrDefault(s => s.StreamIndex == subtitle.StreamIndex);
        if (subtitleExplicit && (subtitle is null || restored is not null))
        {
            Subtitle = restored;
            SubtitleExplicit = true;
        }
        else
            Subtitle = TrackRanking.PickSubtitle(Audio, _catalog.Subtitles, _userLanguage);
        LastSubtitle = Subtitle
            ?? (lastSubtitle is null ? null : catalog.Subtitles.FirstOrDefault(s => s.StreamIndex == lastSubtitle.StreamIndex));
    }

    public AudioTrack? Audio { get; private set; }
    public SubtitleTrack? Subtitle { get; private set; }
    public bool SubtitleExplicit { get; private set; }

    /// <summary>The last non-null subtitle track of this playback, from the rule or a pick (what C turns back on).</summary>
    public SubtitleTrack? LastSubtitle { get; private set; }

    /// <summary>Switches audio; re-runs the subtitle rule unless the user already picked. Returns the current subtitle.</summary>
    public SubtitleTrack? PickAudio(AudioTrack a)
    {
        Audio = a;
        if (!SubtitleExplicit)
        {
            Subtitle = TrackRanking.PickSubtitle(a, _catalog.Subtitles, _userLanguage);
            if (Subtitle is not null) LastSubtitle = Subtitle;
        }
        return Subtitle;
    }

    /// <summary>An explicit subtitle pick; null means Off.</summary>
    public void PickSubtitle(SubtitleTrack? s)
    {
        Subtitle = s;
        if (s is not null) LastSubtitle = s;
        SubtitleExplicit = true;
    }
}

