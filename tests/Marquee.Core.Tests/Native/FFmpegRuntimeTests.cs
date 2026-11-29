using Marquee.Core.Native;

namespace Marquee.Core.Tests.Native;

public class FFmpegRuntimeTests
{
    [Fact]
    public void Initialize_loads_ffmpeg_8()
    {
        FFmpegRuntime.Initialize();
        Assert.Equal(62, FFmpegRuntime.AvFormatMajor);
    }

    [Fact]
    public void Loaded_build_is_LGPL()
    {
        FFmpegRuntime.Initialize();
        Assert.Contains("LGPL", FFmpegRuntime.License);
    }

    [Fact]
    public void Initialize_twice_is_harmless()
    {
        FFmpegRuntime.Initialize();
        FFmpegRuntime.Initialize();
    }
}
