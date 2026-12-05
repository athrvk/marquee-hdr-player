using Marquee.Core.AppData;
using Marquee.Core.Identity;
using Marquee.Core.Launch;
using Marquee.Core.Resume;

namespace Marquee.App;

/// <summary>The app-wide services Main builds once and hands to the App (later tasks add fields).</summary>
/// <param name="Version">The assembly's <c>major.minor.build</c>.</param>
/// <param name="Titles">The title chain's local steps (one per process: it owns an <c>HttpClient</c>).</param>
/// <param name="Cinemeta">The Cinemeta lookup, through the on-disk cache (one per process: it owns an <c>HttpClient</c>).</param>
/// <param name="Resume">Where each file was left (<c>resume.json</c>); thread-safe, loaded on first use.</param>
/// <param name="Settings">The global settings (<c>settings.json</c>, <c>settings-dev.json</c> in a Debug build: the audio sync offset and OLED care); thread-safe, read at launch (OLED care) and at the first open (the audio offset).</param>
/// <param name="Packaged">Whether the process runs with package identity (a Store copy), read once by <c>Main</c> (M11).</param>
/// <param name="Aumid">
/// A packaged build's application user model id (<c>&lt;family&gt;!App</c>), or null when unpackaged or when the family name could
/// not be read (then the card's default check reads "not the default" and its link opens the plain Default apps page).
/// </param>
/// <param name="Update">
/// The update check (M10). Null in a check mode, a registration mode, a packaged build and a Debug build without the dev feed.
/// </param>
sealed record AppServices(
    AppPaths Paths, FirstRunStore FirstRun, Registration Registration, string Version, TitleChain Titles, CinemetaClient Cinemeta,
    ResumeStore Resume, SettingsStore Settings, bool Packaged, string? Aumid, UpdateServices? Update = null);
