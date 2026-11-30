using Marquee.Core.Screen;
using Windows.Media.Playback;

namespace Marquee.App;

/// <summary>What the volume keys act on. The owner's gate (M4 Task 4) passed with the player's own volume on both audio routes.</summary>
interface IVolumeControl
{
    /// <summary>The player's linear volume, 0..1.</summary>
    double Volume { get; set; }

    bool IsMuted { get; set; }
}

/// <summary><see cref="MediaPlayer.Volume"/> and <see cref="MediaPlayer.IsMuted"/>.</summary>
sealed class PlayerVolume(MediaPlayer player) : IVolumeControl
{
    public double Volume
    {
        get => player.Volume;
        set => player.Volume = value;
    }

    public bool IsMuted
    {
        get => player.IsMuted;
        set => player.IsMuted = value;
    }
}

/// <summary>
/// M and ↑ / ↓ (design "Other keys and mouse"): ↑ / ↓ step the shown percentage by 5 (0–100) on <see cref="VolumeCurve"/> and
/// unmute; M toggles mute. Each returns the notice to show. The shown percentage is read back from the player each time, so
/// it starts from whatever the player has. Not saved between runs. UI thread only.
/// </summary>
sealed class VolumeKeys(IVolumeControl control)
{
    public const int StepPercent = 5;

    public int Percent => VolumeCurve.FromPlayer(control.Volume);

    /// <summary>One step up (+1) or down (−1): clamped, unmuted; returns "Volume 60%".</summary>
    public string Step(int direction)
    {
        int percent = Math.Clamp(Percent + Math.Sign(direction) * StepPercent, 0, 100);
        control.Volume = VolumeCurve.ToPlayer(percent);
        control.IsMuted = false;
        return Notices.Volume(percent / 100.0);
    }

    /// <summary>Mutes or unmutes; returns "Muted", or the volume when unmuting.</summary>
    public string ToggleMute()
    {
        bool muted = !control.IsMuted;
        control.IsMuted = muted;
        return muted ? Notices.Muted : Notices.Volume(Percent / 100.0);
    }
}
