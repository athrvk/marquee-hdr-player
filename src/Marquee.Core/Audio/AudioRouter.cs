using System.Buffers.Binary;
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

    /// <summary>MF_MT_USER_DATA: for AAC, the HEAACWAVEINFO fields after WAVEFORMATEX, then the AudioSpecificConfig.</summary>
    internal static readonly Guid UserDataAttribute = new("b6bc765f-4c3b-40a4-bd51-2535b66fe09d");

    /// <summary>MF_MT_AAC_PAYLOAD_TYPE: 0 raw AAC, 1 ADTS.</summary>
    internal static readonly Guid AacPayloadTypeAttribute = new("bfbabe79-7434-4d1c-94f0-72a3b9e17188");

    /// <summary>
    /// Where <paramref name="audio"/> goes. <paramref name="firstPacket"/> is the stream's first packet when it was read
    /// ahead (AAC only, <see cref="MediaDemuxer.PeekFirstPacket"/>): its first bytes tell ADTS from raw AAC.
    /// </summary>
    public static AudioRoute Decide(StreamInfo audio, bool dolbyDecoderPresent, byte[]? firstPacket = null)
    {
        switch (audio.CodecName)
        {
            case "eac3" when dolbyDecoderPresent:
                return Compressed(audio, MediaEncodingSubtypes.Eac3, DefaultDolbyBitrate);
            case "ac3" when dolbyDecoderPresent:
                return Compressed(audio, MediaEncodingSubtypes.Ac3, DefaultDolbyBitrate);
            case "aac":
                return Aac(audio, firstPacket);
            case "mp3":
                return Compressed(audio, MediaEncodingSubtypes.Mp3, DefaultMp3Bitrate);
            default:
                return new AudioRoute.DecodeToPcm();
        }
    }

    /// <summary>
    /// Media Foundation's AAC decoder needs the payload type and, for raw AAC (MP4, MKV), the AudioSpecificConfig in
    /// MF_MT_USER_DATA; without it the stream is silently dropped. ADTS (e.g. MPEG-TS) frames carry their own headers, so
    /// it gets payload type 1 and the bare HEAACWAVEINFO tail. A first packet that starts with the ADTS sync word means
    /// ADTS, and one that doesn't means raw AAC, whatever the extradata; without a first packet, no extradata means ADTS.
    /// </summary>
    static AudioRoute.Compressed Aac(StreamInfo a, byte[]? firstPacket)
    {
        var route = Compressed(a, MediaEncodingSubtypes.Aac, DefaultAacBitrate);
        bool adts = firstPacket is null ? a.ExtraData.Length == 0 : IsAdts(firstPacket);
        ushort payloadType = adts ? (ushort)1 : (ushort)0;
        byte[] config = adts ? [] : a.ExtraData;

        // HEAACWAVEINFO tail: wPayloadType, wAudioProfileLevelIndication (0xFE = unspecified), wStructType,
        // wReserved1, dwReserved2; all little-endian.
        var userData = new byte[12 + config.Length];
        BinaryPrimitives.WriteUInt16LittleEndian(userData, payloadType);
        BinaryPrimitives.WriteUInt16LittleEndian(userData.AsSpan(2), 0xFE);
        config.CopyTo(userData, 12);

        route.Properties.Properties[AacPayloadTypeAttribute] = (uint)payloadType;
        route.Properties.Properties[UserDataAttribute] = userData;
        return route;
    }

    /// <summary>True when <paramref name="packet"/> starts with an ADTS header's 12-bit sync word (0xFFF).</summary>
    internal static bool IsAdts(ReadOnlySpan<byte> packet) =>
        packet.Length >= 2 && packet[0] == 0xFF && (packet[1] & 0xF0) == 0xF0;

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
