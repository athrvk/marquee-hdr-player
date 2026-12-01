using Marquee.Core.AppData;
using Marquee.Core.Identity;
using Marquee.Core.Launch;

namespace Marquee.App;

/// <summary>The app-wide services Main builds once and hands to the App (later tasks add fields).</summary>
/// <param name="Version">The assembly's <c>major.minor.build</c>.</param>
/// <param name="Titles">The title chain's local steps (one per process: it owns an <c>HttpClient</c>).</param>
/// <param name="Cinemeta">The Cinemeta lookup, through the on-disk cache (one per process: it owns an <c>HttpClient</c>).</param>
sealed record AppServices(
    AppPaths Paths, FirstRunStore FirstRun, Registration Registration, string Version, TitleChain Titles, CinemetaClient Cinemeta);
