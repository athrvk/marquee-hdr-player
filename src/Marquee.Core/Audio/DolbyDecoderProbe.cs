using System.Diagnostics;
using Windows.Media.Core;

namespace Marquee.Core.Audio;

public static class DolbyDecoderProbe
{
    /// <summary>
    /// True when Media Foundation lists the Dolby Digital Plus Decoder MFT for E-AC-3.
    /// Never throws: a failure counts as "not present" and the reason goes to <paramref name="log"/> (and Trace).
    /// CodecQuery matches subtypes as GUID strings, so the friendly name "EAC3" would match nothing.
    /// </summary>
    public static async Task<bool> IsPresentAsync(Action<string>? log = null)
    {
        try
        {
            var found = await new CodecQuery().FindAllAsync(CodecKind.Audio, CodecCategory.Decoder, CodecSubtypes.AudioFormatDolbyDDPlus);
            return found.Any(c => c.DisplayName.Contains("Dolby Digital Plus Decoder", StringComparison.OrdinalIgnoreCase));
        }
        catch (Exception ex)
        {
            var msg = $"Dolby decoder probe failed: 0x{ex.HResult:X8} {ex.Message}";
            Trace.TraceWarning(msg);
            log?.Invoke(msg);
            return false;
        }
    }
}
