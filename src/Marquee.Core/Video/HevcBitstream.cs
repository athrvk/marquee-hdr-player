namespace Marquee.Core.Video;

/// <summary>Conversion of MKV/MP4 length-prefixed NAL units to Annex-B, and filtering of Annex-B (MPEG-TS) NAL units.</summary>
public static class HevcBitstream
{
    private static readonly byte[] StartCode = [0, 0, 0, 1];

    /// <summary>The HEVC NAL unit types of the parameter sets: VPS, SPS and PPS.</summary>
    private static readonly HashSet<int> ParameterSetTypes = [32, 33, 34];

    /// <summary>
    /// Parses an HEVCDecoderConfigurationRecord: NAL length size and VPS/SPS/PPS as Annex-B. Only the parameter sets
    /// (NAL types 32, 33, 34) are kept: hvcC may also carry SEI arrays (prefix and suffix SEI), which do not belong in
    /// the sequence header or in front of every keyframe. Each NAL is judged by its own header, so a mislabelled array
    /// can't smuggle one in. Dolby Vision is unaffected: its RPU (NAL 62) and enhancement layer (63) travel in-band in
    /// every frame, and its configuration is in the dvcC/dvvC record, never in hvcC's arrays.
    /// </summary>
    public static (int NalLengthSize, byte[] AnnexBSequenceHeader) ParseHvcC(byte[] hvcc)
    {
        if (hvcc.Length < 23) throw new InvalidDataException("hvcC is too short");
        int nalLengthSize = (hvcc[21] & 3) + 1;
        int arrays = hvcc[22];
        int pos = 23;
        using var ms = new MemoryStream();
        for (int a = 0; a < arrays; a++)
        {
            Need(hvcc, pos, 3);
            int count = (hvcc[pos + 1] << 8) | hvcc[pos + 2];
            pos += 3;
            for (int n = 0; n < count; n++) pos = AppendNal(hvcc, pos, ms, ParameterSetTypes);
        }
        return (nalLengthSize, ms.ToArray());
    }

    /// <summary>Parses an AVCDecoderConfigurationRecord: NAL length size and SPS/PPS as Annex-B.</summary>
    public static (int NalLengthSize, byte[] AnnexBSequenceHeader) ParseAvcC(byte[] avcc)
    {
        if (avcc.Length < 7) throw new InvalidDataException("avcC is too short");
        int nalLengthSize = (avcc[4] & 3) + 1;
        using var ms = new MemoryStream();
        int pos = 5;
        int sps = avcc[pos++] & 0x1F;
        for (int i = 0; i < sps; i++) pos = AppendNal(avcc, pos, ms);
        Need(avcc, pos, 1);
        int pps = avcc[pos++];
        for (int i = 0; i < pps; i++) pos = AppendNal(avcc, pos, ms);
        return (nalLengthSize, ms.ToArray());
    }

    /// <summary>
    /// Replaces each length prefix with a 4-byte start code. NAL units whose HEVC type is in
    /// <paramref name="dropNalTypes"/> are removed.
    /// </summary>
    public static byte[] ToAnnexB(ReadOnlySpan<byte> lengthPrefixed, int nalLengthSize, ISet<int>? dropNalTypes = null)
    {
        if (nalLengthSize is < 1 or > 4) throw new ArgumentOutOfRangeException(nameof(nalLengthSize));
        var output = new byte[lengthPrefixed.Length + lengthPrefixed.Length / 2 + 8];
        int o = 0;
        int i = 0;
        while (i + nalLengthSize <= lengthPrefixed.Length)
        {
            int len = 0;
            for (int k = 0; k < nalLengthSize; k++) len = (len << 8) | lengthPrefixed[i + k];
            i += nalLengthSize;
            if (len <= 0 || len > lengthPrefixed.Length - i) throw new InvalidDataException($"bad NAL length {len} at {i}");
            bool drop = dropNalTypes is not null && dropNalTypes.Contains((lengthPrefixed[i] >> 1) & 0x3F);
            if (!drop)
            {
                if (o + 4 + len > output.Length) Array.Resize(ref output, Math.Max(output.Length * 2, o + 4 + len));
                StartCode.CopyTo(output, o);
                lengthPrefixed.Slice(i, len).CopyTo(output.AsSpan(o + 4));
                o += 4 + len;
            }
            i += len;
        }
        return output.AsSpan(0, o).ToArray();
    }

    /// <summary>
    /// True when the data starts with an Annex-B start code (00 00 01 or 00 00 00 01). MPEG-TS (and AVI) extradata is
    /// already Annex-B parameter sets; MKV/MP4 extradata is an hvcC/avcC record, which never starts that way
    /// (its first byte, configurationVersion, is 1).
    /// </summary>
    public static bool IsAnnexB(ReadOnlySpan<byte> data) =>
        data.Length >= 3 && data[0] == 0 && data[1] == 0 && (data[2] == 1 || (data.Length >= 4 && data[2] == 0 && data[3] == 1));

    /// <summary>
    /// Removes Annex-B NAL units whose HEVC type is in <paramref name="dropNalTypes"/>; returns the data unchanged when
    /// there is nothing to drop. NAL units are split at 3- and 4-byte start codes.
    /// </summary>
    public static byte[] FilterAnnexB(byte[] annexB, ISet<int>? dropNalTypes)
    {
        if (dropNalTypes is null || dropNalTypes.Count == 0) return annexB;
        var output = new byte[annexB.Length];
        int o = 0;
        int start = NextStartCode(annexB, 0, out int codeLength);
        if (start < 0) return annexB; // not Annex-B after all: leave it to the decoder
        while (start >= 0)
        {
            int payload = start + codeLength;
            int next = NextStartCode(annexB, payload, out int nextCodeLength);
            int end = next < 0 ? annexB.Length : next;
            bool drop = payload < end && dropNalTypes.Contains((annexB[payload] >> 1) & 0x3F);
            if (!drop)
            {
                annexB.AsSpan(start, end - start).CopyTo(output.AsSpan(o));
                o += end - start;
            }
            start = next;
            codeLength = nextCodeLength;
        }
        return output.AsSpan(0, o).ToArray();
    }

    /// <summary>Offset of the next start code at or after <paramref name="from"/> (a 4-byte one counts from its first zero), or -1.</summary>
    private static int NextStartCode(byte[] data, int from, out int length)
    {
        for (int i = from; i + 2 < data.Length; i++)
        {
            if (data[i] != 0 || data[i + 1] != 0) continue;
            if (data[i + 2] == 1)
            {
                bool four = i > from && data[i - 1] == 0;
                length = four ? 4 : 3;
                return four ? i - 1 : i;
            }
        }
        length = 0;
        return -1;
    }

    /// <summary>
    /// Appends a 16-bit length-prefixed NAL unit as Annex-B and returns the position after it. With
    /// <paramref name="keepHevcTypes"/>, an HEVC NAL unit of any other type (or an empty one) is skipped.
    /// </summary>
    private static int AppendNal(byte[] data, int pos, MemoryStream ms, ISet<int>? keepHevcTypes = null)
    {
        Need(data, pos, 2);
        int len = (data[pos] << 8) | data[pos + 1];
        pos += 2;
        Need(data, pos, len);
        if (keepHevcTypes is null || (len > 0 && keepHevcTypes.Contains((data[pos] >> 1) & 0x3F)))
        {
            ms.Write(StartCode);
            ms.Write(data, pos, len);
        }
        return pos + len;
    }

    private static void Need(byte[] data, int pos, int count)
    {
        if (pos < 0 || count < 0 || pos + count > data.Length) throw new InvalidDataException("truncated decoder configuration record");
    }
}
