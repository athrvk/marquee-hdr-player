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

    // HDR10 static metadata (Windows SDK um/mfapi.h), all UINT32: MF_MT_MAX_MASTERING_LUMINANCE (nits),
    // MF_MT_MIN_MASTERING_LUMINANCE (0.0001 nits), MF_MT_MAX_LUMINANCE_LEVEL (MaxCLL, nits),
    // MF_MT_MAX_FRAME_AVERAGE_LUMINANCE_LEVEL (MaxFALL, nits).
    private static readonly Guid MaxMasteringLuminance = new("d6c6b997-272f-4ca1-8d00-8042111a0ff6");
    private static readonly Guid MinMasteringLuminance = new("839a4460-4e7e-4b4f-ae79-cc08905c7b27");
    private static readonly Guid MaxLuminanceLevel = new("50253128-c110-4de4-98ae-46a324fae6da");
    private static readonly Guid MaxFrameAverageLuminanceLevel = new("58d4bf57-6f52-4733-a195-a9e29ecf9e27");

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
    /// extradata and Annex-B packets, which pass through (minus the profile 7 drop set). An MPEG-TS stream whose
    /// extradata is empty (FFmpeg found no parameter sets while probing) is Annex-B too, with an empty header.
    /// </summary>
    private static VideoPlan BuildHevc(StreamInfo video, bool dolbyVisionInstalled)
    {
        bool annexB = video.ExtraData.Length == 0 || HevcBitstream.IsAnnexB(video.ExtraData);
        var (lengthSize, header) = annexB ? (0, video.ExtraData) : HevcBitstream.ParseHvcC(video.ExtraData);
        var props = Create(VideoEncodingProperties.CreateHevc(), "HEVC", video);
        if (video.ExtraData.Length > 0) props.Properties[SequenceHeader] = header; // none to give without extradata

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
        else
        {
            SetHdr10(props, video);
        }

        Func<DemuxPacket, byte[]> toAnnexB = annexB
            ? p => HevcBitstream.FilterAnnexB(p.Data, drop)
            : p => HevcBitstream.ToAnnexB(p.Data, lengthSize, drop);
        return new VideoPlan(props, KeyframePrefixer(header, toAnnexB, hevc: true), dvCodec);
    }

    /// <summary>
    /// MKV/MP4 carry an avcC record and length-prefixed packets. MPEG-TS (and AVI) carry Annex-B parameter sets as the
    /// extradata and Annex-B packets, which pass through unchanged. Empty extradata means Annex-B with an empty header,
    /// as for HEVC.
    /// </summary>
    private static VideoPlan BuildH264(StreamInfo video)
    {
        bool annexB = video.ExtraData.Length == 0 || HevcBitstream.IsAnnexB(video.ExtraData);
        var (lengthSize, header) = annexB ? (0, video.ExtraData) : HevcBitstream.ParseAvcC(video.ExtraData);
        var props = Create(VideoEncodingProperties.CreateH264(), "H264", video);
        if (video.ExtraData.Length > 0) props.Properties[SequenceHeader] = header; // none to give without extradata
        SetHdr10(props, video);
        Func<DemuxPacket, byte[]> toAnnexB = annexB ? p => p.Data : p => HevcBitstream.ToAnnexB(p.Data, lengthSize);
        return new VideoPlan(props, KeyframePrefixer(header, toAnnexB, hevc: false), null);
    }

    /// <summary>
    /// The packet-to-sample conversion for HEVC and H.264: the packet as Annex-B, keyframes with the parameter sets in
    /// front (after a leading AUD, <see cref="WithParameterSets"/>).
    /// <list type="bullet">
    /// <item>With a header (hvcC/avcC or Annex-B extradata), every keyframe gets it, as it always has.</item>
    /// <item>Without one (MPEG-TS whose extradata is empty), the parameter sets of the first keyframe that carries any are
    /// kept, and go in front of a later keyframe that carries none; a keyframe that carries its own is left as it is, and
    /// so is one that comes before any were seen.</item>
    /// </list>
    /// The kept parameter sets live in the closure: the pump thread is the only caller.
    /// </summary>
    private static Func<DemuxPacket, byte[]> KeyframePrefixer(byte[] header, Func<DemuxPacket, byte[]> toAnnexB, bool hevc)
    {
        if (header.Length > 0) return p => WithParameterSets(p, header, toAnnexB(p), hevc);

        byte[]? inBand = null;
        return p =>
        {
            var annexB = toAnnexB(p);
            if (!p.IsKeyframe) return annexB;
            var own = HevcBitstream.ParameterSets(annexB, hevc);
            if (own.Length > 0)
            {
                inBand ??= own;
                return annexB;
            }
            return inBand is null ? annexB : WithParameterSets(p, inBand, annexB, hevc);
        };
    }

    /// <summary>
    /// Prefixes keyframes with the Annex-B parameter sets (VPS/SPS/PPS, from hvcC/avcC or Annex-B extradata). Media
    /// Foundation's decoder behind a MediaStreamSource does not use MF_MT_MPEG_SEQUENCE_HEADER, and MP4/MKV keyframes
    /// usually carry no in-band parameter sets, so without this it never decodes a frame. Repeating them is legal and
    /// harmless (MPEG-TS keyframes usually carry them already). They go after a leading access unit delimiter, which
    /// must be the access unit's first NAL unit (MPEG-TS keyframes usually start with one).
    /// </summary>
    private static byte[] WithParameterSets(DemuxPacket packet, byte[] header, byte[] annexB, bool hevc)
    {
        if (!packet.IsKeyframe || header.Length == 0) return annexB;
        int at = HevcBitstream.AfterLeadingAud(annexB, hevc);
        var sample = new byte[header.Length + annexB.Length];
        annexB.AsSpan(0, at).CopyTo(sample);
        header.CopyTo(sample, at);
        annexB.AsSpan(at).CopyTo(sample.AsSpan(at + header.Length));
        return sample;
    }

    private static VideoPlan BuildAv1(StreamInfo video)
    {
        var props = Create(new VideoEncodingProperties(), null, video);
        props.Properties[SubtypeAttribute] = Av1Subtype;
        SetHdr10(props, video);
        return new VideoPlan(props, p => p.Data, null);
    }

    /// <summary>
    /// The HDR10 static metadata attributes (mastering display luminance, MaxCLL, MaxFALL), each only when its value is
    /// known and above 0. Called only for a stream that gets no Dolby Vision codec string: the DV recipe stays as it is.
    /// </summary>
    private static void SetHdr10(VideoEncodingProperties props, StreamInfo video)
    {
        var values = Hdr10Values.From(video);
        if (values.MaxMastering is { } max) props.Properties[MaxMasteringLuminance] = max;
        if (values.MinMastering is { } min) props.Properties[MinMasteringLuminance] = min;
        if (values.MaxCll is { } cll) props.Properties[MaxLuminanceLevel] = cll;
        if (values.MaxFall is { } fall) props.Properties[MaxFrameAverageLuminanceLevel] = fall;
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
