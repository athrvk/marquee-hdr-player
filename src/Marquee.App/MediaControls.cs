using Marquee.Core.Playback;
using Microsoft.UI.Dispatching;
using Windows.Media;

namespace Marquee.App;

/// <summary>
/// Windows' media keys and media flyout (design M6 "Media keys and the media flyout"): Marquee drives the window's
/// <see cref="SystemMediaTransportControls"/> itself, from the play intent, with the player's own command manager off.
/// The window feeds it the state (<see cref="Update"/>), the title (<see cref="SetTitle"/>) and the timeline
/// (<see cref="SetTimeline"/>) on the UI thread; the buttons come back as <see cref="PlayPause"/> and <see cref="Next"/>,
/// on the UI thread. Previous, fast-forward, rewind and stop are off, and seeks from the flyout are not taken.
/// <para>
/// An unpackaged window gets its controls through the WinRT interop (<c>ISystemMediaTransportControlsInterop</c>), which
/// the Windows SDK projection wraps as <see cref="SystemMediaTransportControlsInterop.GetForWindow"/>. If that fails, the
/// log says so and every call is a no-op: the media keys then do nothing, and playback is untouched.
/// </para>
/// </summary>
sealed class MediaControls : IDisposable
{
    readonly SystemMediaTransportControls? _smtc;
    readonly DispatcherQueue _ui;
    MediaControlsState? _state;
    (string Title, string? Subtitle)? _shownTitle;
    TimeSpan _timelineDuration;
    bool _disposed;

    /// <summary>Play (true) or Pause (false) from a media key or the flyout (UI thread).</summary>
    public event Action<bool>? PlayPause;

    /// <summary>Next from a media key or the flyout (UI thread); enabled only while Play next is offered.</summary>
    public event Action? Next;

    public MediaControls(IntPtr hwnd, DispatcherQueue ui)
    {
        _ui = ui;
        try
        {
            var smtc = SystemMediaTransportControlsInterop.GetForWindow(hwnd);
            smtc.IsEnabled = true;
            smtc.IsPlayEnabled = false;
            smtc.IsPauseEnabled = false;
            smtc.IsNextEnabled = false;
            smtc.IsPreviousEnabled = false;
            smtc.IsFastForwardEnabled = false;
            smtc.IsRewindEnabled = false;
            smtc.IsStopEnabled = false;
            smtc.IsRecordEnabled = false;
            smtc.IsChannelUpEnabled = false;
            smtc.IsChannelDownEnabled = false;
            smtc.PlaybackStatus = MediaPlaybackStatus.Closed;
            smtc.DisplayUpdater.Type = MediaPlaybackType.Video;
            smtc.ButtonPressed += OnButtonPressed;
            _smtc = smtc;
            AppLog.Info("media controls: taken for the window (the player's command manager is off)");
        }
        catch (Exception ex)
        {
            AppLog.Warn($"media controls: not available, the media keys do nothing: {ex.GetType().Name}: {ex.Message}");
        }
    }

    /// <summary>The status and the enabled buttons (UI thread). A repeat of the current state does nothing.</summary>
    public void Update(MediaControlsState state)
    {
        if (_disposed || _smtc is null || state == _state) return;
        _state = state;
        try
        {
            _smtc.PlaybackStatus = state.Status switch
            {
                MediaStatus.Playing => MediaPlaybackStatus.Playing,
                MediaStatus.Paused => MediaPlaybackStatus.Paused,
                MediaStatus.Stopped => MediaPlaybackStatus.Stopped,
                _ => MediaPlaybackStatus.Closed,
            };
            _smtc.IsPlayEnabled = state.PlayEnabled;
            _smtc.IsPauseEnabled = state.PauseEnabled;
            _smtc.IsNextEnabled = state.NextEnabled;
            AppLog.Info($"media controls: status={state.Status} play={OnOff(state.PlayEnabled)} " +
                $"pause={OnOff(state.PauseEnabled)} next={OnOff(state.NextEnabled)}");
        }
        catch (Exception ex)
        {
            AppLog.Warn($"media controls: the status could not be set: {ex.Message}");
        }
    }

    /// <summary>The flyout's title and the line under it (UI thread). A repeat does nothing.</summary>
    public void SetTitle(string title, string? subtitle)
    {
        if (_disposed || _smtc is null || _shownTitle == (title, subtitle)) return;
        _shownTitle = (title, subtitle);
        try
        {
            var display = _smtc.DisplayUpdater;
            display.Type = MediaPlaybackType.Video;
            display.VideoProperties.Title = title;
            display.VideoProperties.Subtitle = subtitle ?? "";
            display.Update();
            AppLog.Info($"media controls: title \"{title}\"{(subtitle is null ? "" : $" / \"{subtitle}\"")}");
        }
        catch (Exception ex)
        {
            AppLog.Warn($"media controls: the title could not be set: {ex.Message}");
        }
    }

    /// <summary>
    /// The flyout's timeline (UI thread): only once the duration is known (a zero or unknown duration leaves it as it was).
    /// The position is clamped to the duration. Seeking from the flyout stays off (no position requests are taken).
    /// </summary>
    public void SetTimeline(TimeSpan position, TimeSpan duration)
    {
        if (_disposed || _smtc is null || duration <= TimeSpan.Zero) return;
        if (position < TimeSpan.Zero) position = TimeSpan.Zero;
        if (position > duration) position = duration;
        try
        {
            _smtc.UpdateTimelineProperties(new SystemMediaTransportControlsTimelineProperties
            {
                StartTime = TimeSpan.Zero,
                MinSeekTime = TimeSpan.Zero,
                Position = position,
                MaxSeekTime = duration,
                EndTime = duration,
            });
            if (duration != _timelineDuration)
            {
                _timelineDuration = duration;
                AppLog.Info($"media controls: timeline {position:hh\\:mm\\:ss} of {duration:hh\\:mm\\:ss}");
            }
        }
        catch (Exception ex)
        {
            AppLog.Warn($"media controls: the timeline could not be set: {ex.Message}");
        }
    }

    /// <summary>A button from Windows (any thread): Play, Pause and Next go to the UI thread; anything else is ignored.</summary>
    void OnButtonPressed(SystemMediaTransportControls sender, SystemMediaTransportControlsButtonPressedEventArgs e)
    {
        var button = e.Button;
        _ui.TryEnqueue(() =>
        {
            if (_disposed) return;
            AppLog.Info($"media controls: {button} pressed");
            switch (button)
            {
                case SystemMediaTransportControlsButton.Play: PlayPause?.Invoke(true); break;
                case SystemMediaTransportControlsButton.Pause: PlayPause?.Invoke(false); break;
                case SystemMediaTransportControlsButton.Next: Next?.Invoke(); break;
            }
        });
    }

    static string OnOff(bool on) => on ? "on" : "off";

    /// <summary>Clears the flyout and lets the controls go (UI thread, at the window's teardown).</summary>
    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        if (_smtc is null) return;
        _smtc.ButtonPressed -= OnButtonPressed;
        _smtc.DisplayUpdater.ClearAll();
        _smtc.PlaybackStatus = MediaPlaybackStatus.Closed;
        _smtc.IsEnabled = false;
    }
}
