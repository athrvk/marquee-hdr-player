using Marquee.Core.Audio;
using Marquee.Core.Video;

namespace Marquee.Core.Playback;

/// <summary>
/// What this machine can do for playback: Dolby Vision tags, and Windows decoding Dolby audio itself,
/// plus the user's display language (a BCP 47 tag such as "en-US").
/// </summary>
public sealed record PlaybackEnvironment(bool DolbyVisionInstalled, bool DolbyDecoderPresent, string PreferredLanguage = "en")
{
    /// <summary>
    /// Probes the machine. Never throws: a failed probe counts as "not available", and why goes to <paramref name="log"/>.
    /// </summary>
    public static async Task<PlaybackEnvironment> DetectAsync(Action<string>? log = null)
    {
        var dv = DolbyVisionSupport.IsInstalled();
        var decoder = await DolbyDecoderProbe.IsPresentAsync(log).ConfigureAwait(false);
        return new(dv, decoder, DetectLanguage(log));
    }

    /// <summary>The first Windows display language, or "en" when it can't be read.</summary>
    private static string DetectLanguage(Action<string>? log)
    {
        try
        {
            var languages = Windows.System.UserProfile.GlobalizationPreferences.Languages;
            return languages.Count > 0 && !string.IsNullOrWhiteSpace(languages[0]) ? languages[0] : "en";
        }
        catch (Exception ex)
        {
            log?.Invoke($"Language probe failed: 0x{ex.HResult:X8} {ex.Message}");
            return "en";
        }
    }
}
