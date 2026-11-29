using Marquee.Core.Demux;
using Windows.Media.MediaProperties;

namespace Marquee.Core.Audio;

/// <summary>Where one audio stream goes: straight to Windows still compressed, or decoded to PCM by FFmpeg.</summary>
public abstract record AudioRoute
{
    private AudioRoute() { }

    public sealed record Compressed(AudioEncodingProperties Properties) : AudioRoute;

    public sealed record DecodeToPcm : AudioRoute;
}

public static class AudioRouter
{
    /// <summary>Used when the container reports no bitrate for a compressed stream.</summary>
    internal const uint DefaultDolbyBitrate = 640_000;
    internal const uint DefaultAacBitrate = 256_000;
    internal const uint DefaultMp3Bitrate = 320_000;

    public static AudioRoute Decide(StreamInfo audio, bool dolbyDecoderPresent)
    {
        switch (audio.CodecName)
        {
            case "eac3" when dolbyDecoderPresent:
                return Compressed(audio, MediaEncodingSubtypes.Eac3, DefaultDolbyBitrate);
            case "ac3" when dolbyDecoderPresent:
                return Compressed(audio, MediaEncodingSubtypes.Ac3, DefaultDolbyBitrate);
            case "aac":
                return Compressed(audio, MediaEncodingSubtypes.Aac, DefaultAacBitrate);
            case "mp3":
                return Compressed(audio, MediaEncodingSubtypes.Mp3, DefaultMp3Bitrate);
            default:
                return new AudioRoute.DecodeToPcm();
        }
    }

    // Same minimal descriptor the DV spike proved: subtype, channels, rate, bitrate and nothing else.
    static AudioRoute.Compressed Compressed(StreamInfo a, string subtype, uint defaultBitrate) =>
        new(new AudioEncodingProperties
        {
            Subtype = subtype,
            ChannelCount = (uint)a.Channels,
            SampleRate = (uint)a.SampleRate,
            Bitrate = a.BitRate > 0 ? (uint)Math.Min(a.BitRate, uint.MaxValue) : defaultBitrate,
        });
}
