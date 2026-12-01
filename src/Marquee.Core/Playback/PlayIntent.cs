namespace Marquee.Core.Playback;

/// <summary>What a pause/play toggle does: pause the player, or play it.</summary>
public enum PlayToggle { Pause, Play }

/// <summary>
/// Whether playback counts as paused, from what the player reports and the Play last asked of it. One rule, kept by
/// <see cref="PlaybackStatus"/> (the buffering line) and <see cref="Screen.ScreenModel"/> (the paused card) alike, each
/// under its own lock (a mutable struct: keep it in a field and change it in place).
/// <para>
/// Media Foundation holds a Play while a start of the source's is open (a seek's Starting deferral waiting on the
/// network, its own re-seek included): it keeps reporting Paused, then applies the last Play or Pause once the start
/// lands, reporting Buffering, Paused and Playing. So a Play asked for counts as playing until the player reports
/// Playing, a Pause is asked for, or the item goes; the Paused that passes during the landing is no pause.
/// </para>
/// </summary>
public struct PlayIntent
{
    private bool _playerPaused, _playPending;

    /// <summary>Paused: the player reports Paused and no Play is pending.</summary>
    public readonly bool Paused => _playerPaused && !_playPending;

    /// <summary>A Play was asked for and the player hasn't reported Playing since.</summary>
    public readonly bool PlayPending => _playPending;

    /// <summary>The player reports Paused (true) or any other state (false).</summary>
    public void OnPlayerPaused(bool paused) => _playerPaused = paused;

    /// <summary>The player reports Playing: a pending Play is done.</summary>
    public void OnPlaying()
    {
        _playerPaused = false;
        _playPending = false;
    }

    /// <summary>Play was asked of the player (the user's toggle, or the app's own start).</summary>
    public void PlayRequested() => _playPending = true;

    /// <summary>Pause was asked of the player: a pending Play is dropped (the player applies the last of the two).</summary>
    public void PauseRequested() => _playPending = false;

    /// <summary>The item went (it ended, or a Retry replaces it): a pending Play goes with it.</summary>
    public void Clear() => _playPending = false;

    /// <summary>
    /// The toggle (Space or a click): Pause when the player runs (Playing, Buffering, Opening) or a Play is pending,
    /// else Play. The choice is recorded as asked for.
    /// </summary>
    public PlayToggle Toggle(bool playerRunning)
    {
        if (playerRunning || _playPending)
        {
            PauseRequested();
            return PlayToggle.Pause;
        }
        PlayRequested();
        return PlayToggle.Play;
    }
}
