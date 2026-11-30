using Marquee.Core.Audio;
using Marquee.Core.Demux;
using Marquee.Core.IO;
using Marquee.Core.Playback;
using Marquee.Core.Tests.IO;

namespace Marquee.Core.Tests.Playback;

/// <summary>
/// <see cref="MarqueeSource.Open(IByteSource, PlaybackEnvironment)"/> on a worker under the hang guard. Open reads the
/// container header synchronously, so a regression there would otherwise hang the whole run instead of failing one
/// test. The bound only catches a hang; it is never what a test measures. Exceptions from Open come through as they are.
/// </summary>
internal static class GuardedOpen
{
    public static MarqueeSource Open(IByteSource source, PlaybackEnvironment env) =>
        Run(() => MarqueeSource.Open(source, env));

    public static MarqueeSource Open(
        IByteSource source, PlaybackEnvironment env, Func<StreamInfo, PcmDecoder> createPcmDecoder,
        long overflowLimitBytes = PacketPump.DefaultOverflowLimitBytes,
        long overflowCeilingBytes = PacketPump.DefaultOverflowCeilingBytes) =>
        Run(() => MarqueeSource.Open(source, env, createPcmDecoder, overflowLimitBytes, overflowCeilingBytes));

    private static MarqueeSource Run(Func<MarqueeSource> open)
    {
        var task = Task.Run(open);
        Assert.True(Task.WaitAny([task], Guard.HangGuard) == 0, "hung: opening the source");
        return task.GetAwaiter().GetResult();
    }
}
