namespace Marquee.Core.Demux;

public enum StreamKind { Video, Audio, Subtitle, Other }

/// <summary>
/// Description of one demuxed stream.
/// <see cref="Profile"/> is the FFmpeg codec profile (E-AC-3 Atmos = 30).
/// <see cref="ColorTransfer"/>, <see cref="ColorPrimaries"/>, <see cref="ColorSpace"/> and
/// <see cref="ColorRange"/> are FFmpeg enum values.
/// <see cref="IsAttachedPicture"/> marks a video stream that is only a cover image (e.g. an MKV cover attachment).
/// <see cref="StartTime"/> is the stream's first timestamp, in the same time domain as <see cref="DemuxPacket.Timestamp"/>
/// (about 1.4 s for a typical MPEG-TS file, 0 for most MKV/MP4), or null when unknown.
/// <see cref="Mastering"/> and <see cref="Light"/> are the HDR10 static metadata FFmpeg found for the stream (container or
/// codec level), or null when it has none.
/// <see cref="DiscardedAtOpen"/> marks a stream FFmpeg set to discard-all at open: the MP4 chapter text track. It is not a track
/// to list or read.
/// </summary>
public sealed record StreamInfo(
    int Index,
    StreamKind Kind,
    string CodecName,
    string? Language,
    string? Title,
    bool IsDefault,
    bool IsForced,
    bool IsCommentary,
    bool IsHearingImpaired,
    bool IsVisualImpaired,
    int Channels,
    ulong ChannelLayoutMask,
    int SampleRate,
    long BitRate,
    int Profile,
    int Width,
    int Height,
    double FrameRate,
    int ColorTransfer,
    int ColorPrimaries,
    int ColorSpace,
    int ColorRange,
    byte[] ExtraData,
    DoviConfig? Dovi,
    bool IsAttachedPicture = false,
    TimeSpan? StartTime = null,
    MasteringDisplay? Mastering = null,
    ContentLight? Light = null,
    bool DiscardedAtOpen = false);
