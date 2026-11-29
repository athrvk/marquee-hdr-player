namespace Marquee.Core.Demux;

public enum StreamKind { Video, Audio, Subtitle, Other }

/// <summary>
/// Description of one demuxed stream.
/// <see cref="Profile"/> is the FFmpeg codec profile (E-AC-3 Atmos = 30).
/// <see cref="ColorTransfer"/>, <see cref="ColorPrimaries"/>, <see cref="ColorSpace"/> and
/// <see cref="ColorRange"/> are FFmpeg enum values.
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
    DoviConfig? Dovi);
