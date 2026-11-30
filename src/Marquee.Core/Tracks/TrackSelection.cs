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
    }

    public AudioTrack? Audio { get; private set; }
    public SubtitleTrack? Subtitle { get; private set; }
    public bool SubtitleExplicit { get; private set; }

    /// <summary>Switches audio; re-runs the subtitle rule unless the user already picked. Returns the current subtitle.</summary>
    public SubtitleTrack? PickAudio(AudioTrack a)
    {
        Audio = a;
        if (!SubtitleExplicit) Subtitle = TrackRanking.PickSubtitle(a, _catalog.Subtitles, _userLanguage);
        return Subtitle;
    }

    /// <summary>An explicit subtitle pick; null means Off.</summary>
    public void PickSubtitle(SubtitleTrack? s)
    {
        Subtitle = s;
        SubtitleExplicit = true;
    }
}
