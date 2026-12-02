namespace Marquee.Core.Video;

/// <summary>Conversion of MKV/MP4 length-prefixed NAL units to Annex-B, and filtering of Annex-B (MPEG-TS) NAL units.</summary>
public static class HevcBitstream
{
    private static readonly byte[] StartCode = [0, 0, 0, 1];

    /// <summary>The HEVC NAL unit types of the parameter sets: VPS, SPS and PPS.</summary>
    private static readonly HashSet<int> ParameterSetTypes = [32, 33, 34];

    /// <summary>The HEVC NAL unit type of a prefix SEI.</summary>
    private const int PrefixSeiType = 39;

    /// <summary>SEI payload types of HDR10 static metadata: mastering display colour volume (137), content light level (144).</summary>
    private const int MasteringDisplayColourVolume = 137, ContentLightLevelInfo = 144;

    /// <summary>
    /// Parses an HEVCDecoderConfigurationRecord: NAL length size and the parameter sets as Annex-B, in hvcC order. Kept: VPS,
    /// SPS and PPS (NAL types 32, 33, 34), and a prefix SEI (39) whose every message is HDR10 static metadata (mastering
    /// display colour volume or content light level), so an HDR10 file that carries it only in hvcC still delivers it
    /// in-band in front of each keyframe. Dropped: suffix SEI (40), a prefix SEI with any other message (or malformed), and
    /// any other NAL type. Each NAL is judged by its own header, so a mislabelled array can't smuggle one in. Dolby Vision is
    /// unaffected: its RPU (NAL 62) and enhancement layer (63) travel in-band in every frame, and its configuration is in the
    /// dvcC/dvvC record, never in hvcC's arrays.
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
            for (int n = 0; n < count; n++) pos = AppendNal(hvcc, pos, ms, KeepInHevcPrefix);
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

    /// <summary>The H.264 NAL unit types of the parameter sets: SPS and PPS.</summary>
    private static readonly HashSet<int> AvcParameterSetTypes = [7, 8];

    /// <summary>The access unit delimiter's NAL unit type: 35 in HEVC, 9 in H.264.</summary>
    private const int HevcAudType = 35, AvcAudType = 9;

    /// <summary>
    /// The parameter sets an Annex-B access unit carries in-band, in their order, each behind a 4-byte start code: VPS, SPS
    /// and PPS (HEVC NAL types 32, 33, 34) or SPS and PPS (H.264 types 7, 8). Empty when it carries none (or isn't Annex-B).
    /// </summary>
    internal static byte[] ParameterSets(ReadOnlySpan<byte> annexB, bool hevc)
    {
        var types = hevc ? ParameterSetTypes : AvcParameterSetTypes;
        using var ms = new MemoryStream();
        int start = NextStartCode(annexB, 0, out int codeLength);
        while (start >= 0)
        {
            int payload = start + codeLength;
            int next = NextStartCode(annexB, payload, out int nextCodeLength);
            int end = next < 0 ? annexB.Length : next;
            if (payload < end && types.Contains(NalType(annexB[payload], hevc)))
            {
                ms.Write(StartCode);
                ms.Write(annexB[payload..end]);
            }
            start = next;
            codeLength = nextCodeLength;
        }
        return ms.ToArray();
    }

    /// <summary>
    /// Where a header may go in an Annex-B access unit: the offset just past its first NAL unit when that is an access unit
    /// delimiter (HEVC type 35, H.264 type 9), which must stay first; else 0. The offset is where the next start code
    /// begins, or the end when the delimiter is alone.
    /// </summary>
    internal static int AfterLeadingAud(ReadOnlySpan<byte> annexB, bool hevc)
    {
        int start = NextStartCode(annexB, 0, out int codeLength);
        if (start != 0) return 0; // not Annex-B, or something before the first start code
        int payload = codeLength;
        if (payload >= annexB.Length || NalType(annexB[payload], hevc) != (hevc ? HevcAudType : AvcAudType)) return 0;
        int next = NextStartCode(annexB, payload, out _);
        return next < 0 ? annexB.Length : next;
    }

    private static int NalType(byte header, bool hevc) => hevc ? (header >> 1) & 0x3F : header & 0x1F;

    /// <summary>Offset of the next start code at or after <paramref name="from"/> (a 4-byte one counts from its first zero), or -1.</summary>
    private static int NextStartCode(ReadOnlySpan<byte> data, int from, out int length)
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
    /// <paramref name="keep"/>, a NAL unit it rejects (it sees the NAL's bytes, header included) is skipped; an empty one always is.
    /// </summary>
    private static int AppendNal(byte[] data, int pos, MemoryStream ms, Func<ReadOnlySpan<byte>, bool>? keep = null)
    {
        Need(data, pos, 2);
        int len = (data[pos] << 8) | data[pos + 1];
        pos += 2;
        Need(data, pos, len);
        if (keep is null || (len > 0 && keep(data.AsSpan(pos, len))))
        {
            ms.Write(StartCode);
            ms.Write(data, pos, len); // the original bytes, emulation-prevention bytes included
        }
        return pos + len;
    }

    /// <summary>True for a parameter set, or a prefix SEI that holds only HDR10 static metadata (<see cref="ParseHvcC"/>).</summary>
    private static bool KeepInHevcPrefix(ReadOnlySpan<byte> nal)
    {
        if (nal.Length < 2) return false; // no full NAL header
        int type = (nal[0] >> 1) & 0x3F;
        return ParameterSetTypes.Contains(type) || (type == PrefixSeiType && IsStaticHdrSei(nal[2..]));
    }

    /// <summary>
    /// True when the SEI payload (after the 2-byte NAL header) holds at least one message and every message is HDR10 static
    /// metadata. The messages are read from the RBSP (emulation-prevention bytes removed): payload type and size each in the
    /// 0xFF-extension coding, up to the rbsp trailing bits (a 0x80 byte, then only zeros). A size past the end, bytes after
    /// the last message that aren't trailing bits, or no trailing bits at all make it false.
    /// </summary>
    private static bool IsStaticHdrSei(ReadOnlySpan<byte> payload)
    {
        var rbsp = RemoveEmulationPrevention(payload);
        int i = 0, messages = 0;
        while (true)
        {
            if (i >= rbsp.Length) return false; // no rbsp trailing bits
            if (IsTrailingBits(rbsp, i)) return messages > 0;
            if (!ReadCoded(rbsp, ref i, out int payloadType) || !ReadCoded(rbsp, ref i, out int payloadSize)) return false;
            if (payloadSize > rbsp.Length - i) return false;
            if (payloadType is not (MasteringDisplayColourVolume or ContentLightLevelInfo)) return false;
            i += payloadSize;
            messages++;
        }
    }

    /// <summary>An SEI payload type or size: 0xFF bytes each add 255, the first other byte ends it.</summary>
    private static bool ReadCoded(byte[] rbsp, ref int i, out int value)
    {
        value = 0;
        while (i < rbsp.Length && rbsp[i] == 0xFF)
        {
            value += 255;
            i++;
        }
        if (i >= rbsp.Length) return false;
        value += rbsp[i++];
        return true;
    }

    /// <summary>True when the RBSP from <paramref name="i"/> is the stop bit's byte (0x80) followed only by zero bytes.</summary>
    private static bool IsTrailingBits(byte[] rbsp, int i)
    {
        if (rbsp[i] != 0x80) return false;
        for (int k = i + 1; k < rbsp.Length; k++)
            if (rbsp[k] != 0) return false;
        return true;
    }

    /// <summary>The RBSP of a NAL payload: each 0x03 that follows two zero bytes (emulation prevention) is removed.</summary>
    private static byte[] RemoveEmulationPrevention(ReadOnlySpan<byte> payload)
    {
        var rbsp = new List<byte>(payload.Length);
        int zeros = 0;
        foreach (var b in payload)
        {
            if (zeros >= 2 && b == 3)
            {
                zeros = 0;
                continue;
            }
            rbsp.Add(b);
            zeros = b == 0 ? zeros + 1 : 0;
        }
        return [.. rbsp];
    }

    private static void Need(byte[] data, int pos, int count)
    {
        if (pos < 0 || count < 0 || pos + count > data.Length) throw new InvalidDataException("truncated decoder configuration record");
    }
}
