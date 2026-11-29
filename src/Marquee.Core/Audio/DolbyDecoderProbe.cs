using Windows.Media.Core;
using Windows.Media.MediaProperties;

namespace Marquee.Core.Audio;

public static class DolbyDecoderProbe
{
    /// <summary>
    /// True when Media Foundation lists the Dolby Digital Plus Decoder MFT for E-AC-3.
    /// Never throws: any failure counts as "not present".
    /// </summary>
    public static async Task<bool> IsPresentAsync()
    {
        try
        {
            var found = await new CodecQuery().FindAllAsync(CodecKind.Audio, CodecCategory.Decoder, MediaEncodingSubtypes.Eac3);
            return found.Any(c => c.DisplayName.Contains("Dolby Digital Plus Decoder", StringComparison.OrdinalIgnoreCase));
        }
        catch
        {
            return false;
        }
    }
}
