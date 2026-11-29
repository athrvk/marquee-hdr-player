using Marquee.Core.Demux;
using Windows.Media.MediaProperties;

namespace Marquee.Core.Video;

/// <summary>Windows video format for a demuxed stream, plus the packet-to-sample conversion.</summary>
public sealed record VideoPlan(VideoEncodingProperties Properties, Func<DemuxPacket, byte[]> ToSample, string? DvCodecString);

public static class VideoFormatBuilder
{
    private const int AvcolTrcSmpte2084 = 16;

    private static readonly Guid SequenceHeader = new("3c036de7-3ad0-4c9e-9216-ee6d6ac21cb3");
    private static readonly Guid SubtypeAttribute = new("f7e34c9a-42e8-4714-b74b-cb29d72c35e5");
    private static readonly Guid Av1Subtype = new("31305641-0000-0010-8000-00aa00389b71"); // FourCC 'AV01'
    private static readonly Guid Transfer = new("5fb0fce9-be5c-4935-a811-ec838f8eed93");
    private static readonly Guid Primaries = new("dbfbe4d7-0740-4ee0-8192-850ab0e21935");
    private static readonly Guid Matrix = new("3e23d450-2c75-4d25-a00e-b91670d12327");
    private static readonly Guid NominalRange = new("c21b8ee5-b956-4071-8daf-325edf5cab11");
    private static readonly Guid DvCodecStringAttribute = new("8437d4b9-d448-4fcd-9b6b-839bf96c7798");
    private static readonly Guid DvRpuNalType = new("ed336efd-244f-428d-9153-28f399458890");

    private static readonly ISet<int> Profile7Drop = new HashSet<int> { 62, 63 };

    public static VideoPlan Build(StreamInfo video, bool dolbyVisionInstalled)
    {
        switch (video.CodecName)
        {
            case "hevc": return BuildHevc(video, dolbyVisionInstalled);
            case "h264": return BuildH264(video);
            case "av1": return BuildAv1(video);
            default: throw new UnsupportedMediaException($"Video codec '{video.CodecName}' is not supported.");
        }
    }

    /// <summary>
    /// MKV/MP4 carry an hvcC record and length-prefixed packets. MPEG-TS (and AVI) carry Annex-B parameter sets as the
    /// extradata and Annex-B packets, which pass through (minus the profile 7 drop set).
    /// </summary>
    private static VideoPlan BuildHevc(StreamInfo video, bool dolbyVisionInstalled)
    {
        bool annexB = HevcBitstream.IsAnnexB(video.ExtraData);
        var (lengthSize, header) = annexB ? (0, video.ExtraData) : HevcBitstream.ParseHvcC(video.ExtraData);
        var props = Create(VideoEncodingProperties.CreateHevc(), "HEVC", video);
        props.Properties[SequenceHeader] = header;

        if (video.ColorTransfer == AvcolTrcSmpte2084)
        {
            props.Properties[Transfer] = 15u;
            props.Properties[Primaries] = 9u;
            props.Properties[Matrix] = 4u;
            props.Properties[NominalRange] = 2u;
        }

        var dovi = video.Dovi;
        ISet<int>? drop = dovi is { Profile: 7 } ? Profile7Drop : null;
        var dvCodec = DolbyVisionSupport.CodecString(dovi, dolbyVisionInstalled);
        if (dvCodec is not null)
        {
            props.Properties[DvCodecStringAttribute] = dvCodec;
            props.Properties[DvRpuNalType] = 62u;
        }

        Func<DemuxPacket, byte[]> toAnnexB = annexB
            ? p => HevcBitstream.FilterAnnexB(p.Data, drop)
            : p => HevcBitstream.ToAnnexB(p.Data, lengthSize, drop);
        return new VideoPlan(props, p => WithParameterSets(p, header, toAnnexB(p)), dvCodec);
    }

    /// <summary>
    /// MKV/MP4 carry an avcC record and length-prefixed packets. MPEG-TS (and AVI) carry Annex-B parameter sets as the
    /// extradata and Annex-B packets, which pass through unchanged.
    /// </summary>
    private static VideoPlan BuildH264(StreamInfo video)
    {
        bool annexB = HevcBitstream.IsAnnexB(video.ExtraData);
        var (lengthSize, header) = annexB ? (0, video.ExtraData) : HevcBitstream.ParseAvcC(video.ExtraData);
        var props = Create(VideoEncodingProperties.CreateH264(), "H264", video);
        props.Properties[SequenceHeader] = header;
        Func<DemuxPacket, byte[]> toAnnexB = annexB ? p => p.Data : p => HevcBitstream.ToAnnexB(p.Data, lengthSize);
        return new VideoPlan(props, p => WithParameterSets(p, header, toAnnexB(p)), null);
    }

    /// <summary>
    /// Prefixes keyframes with the Annex-B parameter sets (VPS/SPS/PPS, from hvcC/avcC or Annex-B extradata). Media
    /// Foundation's decoder behind a MediaStreamSource does not use MF_MT_MPEG_SEQUENCE_HEADER, and MP4/MKV keyframes
    /// usually carry no in-band parameter sets, so without this it never decodes a frame. Repeating them is legal and
    /// harmless (MPEG-TS keyframes usually carry them already).
    /// </summary>
    private static byte[] WithParameterSets(DemuxPacket packet, byte[] header, byte[] annexB)
    {
        if (!packet.IsKeyframe || header.Length == 0) return annexB;
        var sample = new byte[header.Length + annexB.Length];
        header.CopyTo(sample, 0);
        annexB.CopyTo(sample, header.Length);
        return sample;
    }

    private static VideoPlan BuildAv1(StreamInfo video)
    {
        var props = Create(new VideoEncodingProperties(), null, video);
        props.Properties[SubtypeAttribute] = Av1Subtype;
        return new VideoPlan(props, p => p.Data, null);
    }

    private static VideoEncodingProperties Create(VideoEncodingProperties props, string? subtype, StreamInfo video)
    {
        if (subtype is not null) props.Subtype = subtype; // CreateHevc() yields HEVS, which is not what the DV plugin wants
        props.Width = (uint)video.Width;
        props.Height = (uint)video.Height;
        var (num, den) = ToRational(video.FrameRate);
        props.FrameRate.Numerator = num;
        props.FrameRate.Denominator = den;
        return props;
    }

    private static (uint Num, uint Den) ToRational(double fps)
    {
        if (fps <= 0 || double.IsNaN(fps) || double.IsInfinity(fps)) return (0, 1);
        double ntsc = Math.Round(fps * 1.001);
        if (Math.Abs(fps - ntsc * 1000.0 / 1001.0) < 0.005 && Math.Abs(fps - ntsc) > 0.0005)
            return ((uint)ntsc * 1000, 1001);
        return ((uint)Math.Round(fps * 1000), 1000);
    }
}
