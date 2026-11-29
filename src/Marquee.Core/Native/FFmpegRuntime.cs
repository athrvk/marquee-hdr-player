using FFmpeg.AutoGen;

namespace Marquee.Core.Native;

/// <summary>
/// Locates and binds the FFmpeg 8 shared libraries that ship next to this assembly,
/// and refuses to run against anything that is not an LGPL build.
/// </summary>
public static unsafe class FFmpegRuntime
{
    private static readonly object Gate = new();
    private static bool _initialized;
    private static int _avFormatMajor;
    private static string _license = "";

    public static int AvFormatMajor { get { Initialize(); return _avFormatMajor; } }

    public static string License { get { Initialize(); return _license; } }

    public static void Initialize()
    {
        lock (Gate)
        {
            if (_initialized) return;

            ffmpeg.RootPath = AppContext.BaseDirectory;
            DynamicallyLoadedBindings.Initialize();

            var license = ffmpeg.avutil_license() ?? "";
            if (!license.Contains("LGPL", StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException(
                    $"FFmpeg build is not LGPL (avutil_license: '{license}'). Marquee only ships LGPL FFmpeg.");

            _avFormatMajor = (int)(ffmpeg.avformat_version() >> 16);
            _license = license;
            _initialized = true;
        }
    }
}
