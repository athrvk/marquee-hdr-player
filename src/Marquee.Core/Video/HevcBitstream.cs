namespace Marquee.Core.Video;

/// <summary>Conversion of MKV/MP4 length-prefixed NAL units to Annex-B.</summary>
public static class HevcBitstream
{
    private static readonly byte[] StartCode = [0, 0, 0, 1];

    /// <summary>Parses an HEVCDecoderConfigurationRecord: NAL length size and VPS/SPS/PPS as Annex-B.</summary>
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
            for (int n = 0; n < count; n++) pos = AppendNal(hvcc, pos, ms);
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

    private static int AppendNal(byte[] data, int pos, MemoryStream ms)
    {
        Need(data, pos, 2);
        int len = (data[pos] << 8) | data[pos + 1];
        pos += 2;
        Need(data, pos, len);
        ms.Write(StartCode);
        ms.Write(data, pos, len);
        return pos + len;
    }

    private static void Need(byte[] data, int pos, int count)
    {
        if (pos < 0 || count < 0 || pos + count > data.Length) throw new InvalidDataException("truncated decoder configuration record");
    }
}
