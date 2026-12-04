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
/// <param name="Settings">The global settings (<c>settings.json</c>: the audio sync offset); thread-safe, read at the first open.</param>
/// <param name="Update">
/// The update check (M10). Null in a check mode, a registration mode, a packaged build and a Debug build without the dev feed.
/// </param>
sealed record AppServices(
    AppPaths Paths, FirstRunStore FirstRun, Registration Registration, string Version, TitleChain Titles, CinemetaClient Cinemeta,
    ResumeStore Resume, SettingsStore Settings, UpdateServices? Update = null);
