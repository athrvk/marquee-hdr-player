using Marquee.Core.AppData;
using Marquee.Core.Launch;

namespace Marquee.App;

/// <summary>The app-wide services Main builds once and hands to the App (later tasks add fields).</summary>
/// <param name="Version">The assembly's <c>major.minor.build</c>.</param>
sealed record AppServices(AppPaths Paths, FirstRunStore FirstRun, Registration Registration, string Version);
