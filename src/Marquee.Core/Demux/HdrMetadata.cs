using System.Globalization;

namespace Marquee.Core.Demux;

/// <summary>
/// A stream's mastering display luminance (SMPTE ST 2086), in cd/m² (nits), from FFmpeg's
/// <c>AV_PKT_DATA_MASTERING_DISPLAY_METADATA</c>. Both are null when FFmpeg says <c>has_luminance = 0</c>.
/// </summary>
public sealed record MasteringDisplay(double? MinLuminance, double? MaxLuminance);

/// <summary>A stream's content light level (CTA-861.3), in cd/m²: MaxCLL and MaxFALL, from <c>AV_PKT_DATA_CONTENT_LIGHT_LEVEL</c>.</summary>
public sealed record ContentLight(int MaxCll, int MaxFall);

/// <summary>
/// HDR10 static metadata in Media Foundation's units, each null unless its value is known and above 0:
/// <see cref="MaxMastering"/> in nits (rounded), <see cref="MinMastering"/> in 0.0001 nits, <see cref="MaxCll"/> and
/// <see cref="MaxFall"/> in nits. One place for the video format and the open note, so they can't disagree.
/// </summary>
internal sealed record Hdr10Values(uint? MaxMastering, uint? MinMastering, uint? MaxCll, uint? MaxFall)
{
    public bool Any => MaxMastering is not null || MinMastering is not null || MaxCll is not null || MaxFall is not null;

    public static Hdr10Values From(StreamInfo video) => new(
        Positive(video.Mastering?.MaxLuminance, 1),
        Positive(video.Mastering?.MinLuminance, 10_000),
        Positive(video.Light?.MaxCll, 1),
        Positive(video.Light?.MaxFall, 1));

    /// <summary><c>hdr10 metadata: mastering {max} / {min} nits, MaxCLL {c}, MaxFALL {f}</c>; a value not set reads <c>?</c>.</summary>
    public string Note() =>
        $"hdr10 metadata: mastering {Show(MaxMastering, 1)} / {Show(MinMastering, 10_000)} nits, " +
        $"MaxCLL {Show(MaxCll, 1)}, MaxFALL {Show(MaxFall, 1)}";

    private static uint? Positive(double? value, double scale)
    {
        if (value is not { } v || double.IsNaN(v) || double.IsInfinity(v)) return null;
        double scaled = Math.Round(v * scale, MidpointRounding.AwayFromZero);
        return scaled > 0 && scaled <= uint.MaxValue ? (uint)scaled : null;
    }

    private static string Show(uint? value, double scale) =>
        value is { } v ? (v / scale).ToString("0.####", CultureInfo.InvariantCulture) : "?";
}
