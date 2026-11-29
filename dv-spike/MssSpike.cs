using System.Runtime.InteropServices.WindowsRuntime;
using System.Text.Json;
using Windows.Media.Core;
using Windows.Media.MediaProperties;
using Windows.Media.Playback;
using Windows.Storage;

namespace DvSpike;

/// Gate experiment: feed MKV video packets (located by an ffprobe index, fetched with HTTP range reads)
/// through a MediaStreamSource, and vary only the media-type attributes on the stream descriptor.
/// Question: does MF engage the Dolby Vision plugin when we hand it DV attributes ourselves?
static class MssSpike
{
    record Packet(long Pos, int Size, TimeSpan Pts, TimeSpan? Dts, bool Key);

    static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(20) };
    static readonly byte[] StartCode = [0, 0, 0, 1];

    // Attributes that only matter for display/HDR10; "plain" keeps these so the control is still HDR10.
    static readonly Guid[] PlainKeep =
    [
        new("f7e34c9a-42e8-4714-b74b-cb29d72c35e5"), // MF_MT_SUBTYPE ('HEVC', so only DV attributes differ from "full")
        new("3c036de7-3ad0-4c9e-9216-ee6d6ac21cb3"), // MF_MT_MPEG_SEQUENCE_HEADER
        new("5fb0fce9-be5c-4935-a811-ec838f8eed93"), // MF_MT_TRANSFER_FUNCTION
        new("dbfbe4d7-0740-4ee0-8192-850ab0e21935"), // MF_MT_VIDEO_PRIMARIES
        new("3e23d450-2c75-4d25-a00e-b91670d12327"), // MF_MT_YUV_MATRIX
        new("c21b8ee5-b956-4071-8daf-325edf5cab11"), // MF_MT_VIDEO_NOMINAL_RANGE
        new("e2724bb8-e676-4806-b4b2-a8d6efb44ccd"), // MF_MT_INTERLACE_MODE
    ];

    public static async Task<MediaSource> CreateAsync(SpikeOptions o)
    {
        Log.Section($"mss gate: video={o.MssIndex is not null} audio={o.MssAudioIndex is not null} mode={o.MssMode} drop=[{string.Join(",", o.MssDrop)}]");
        var descriptors = new List<IMediaStreamDescriptor>();
        var duration = TimeSpan.Zero;

        List<Packet> packets = [];
        VideoEncodingProperties? props = null;
        if (o.MssIndex is not null)
        {
            packets = LoadIndex(o.MssIndex);
            Log.Info($"index: {packets.Count} packets, {packets.Count(p => p.Key)} keyframes, last pts={packets[^1].Pts}");

            var reference = await ReferencePropsAsync(o.MssRef!);
            // If the Dolby plugin shows up here, merely opening the reference loaded it and the DLL signal is void.
            Probe.LogNewMediaModules("after reference open");
            props = BuildProps(reference, o.MssMode, o.MssDrop, o.MssKeep);
            if (o.MssCodec is { } codec) props.Properties[SpikeOptions.CodecStringAttribute] = codec;
            Log.Section("descriptor attributes handed to MediaStreamSource");
            Log.Info($"subtype={Names.Subtype(props.Subtype)} {props.Width}x{props.Height} fps={props.FrameRate.Numerator}/{props.FrameRate.Denominator}");
            foreach (var kv in props.Properties)
                Log.Info($"  set {Names.Attribute(kv.Key)} ({kv.Value?.GetType().Name}) = {Names.Value(kv.Value)}");
            descriptors.Add(new VideoStreamDescriptor(props));
            duration = packets.Max(p => p.Pts);
        }

        AudioFeed? audio = null;
        if (o.MssAudioIndex is not null)
        {
            audio = await AudioFeed.CreateAsync(o.MssAudioIndex, o.MssAudioRef);
            descriptors.Add(audio.Descriptor);
            if (audio.LastPts > duration) duration = audio.LastPts;
        }

        var mss = new MediaStreamSource(descriptors[0])
        {
            CanSeek = false,
            Duration = duration,
            BufferTime = TimeSpan.FromSeconds(1),
        };
        for (int d = 1; d < descriptors.Count; d++) mss.AddStreamDescriptor(descriptors[d]);
        mss.Starting += (_, e) => e.Request.SetActualStartPosition(TimeSpan.Zero);
        mss.Closed += (_, e) => Log.Info($"mss closed: {e.Request.Reason}");

        int next = 0, nalLen = 0;
        TimeSpan frame = props is null ? TimeSpan.Zero
            : TimeSpan.FromSeconds((double)props.FrameRate.Denominator / Math.Max(1, props.FrameRate.Numerator));
        mss.SampleRequested += async (_, e) =>
        {
            var deferral = e.Request.GetDeferral();
            try
            {
                if (e.Request.StreamDescriptor is AudioStreamDescriptor)
                {
                    e.Request.Sample = await audio!.NextAsync(o.Source!);
                    return;
                }
                if (next >= packets.Count) { e.Request.Sample = null; Log.Info("mss end of index"); return; }
                var p = packets[next];
                var raw = await FetchAsync(o.Source!, p.Pos, p.Size + 8);
                int hdr = BlockHeaderLength(raw);
                var frameBytes = raw.AsSpan(hdr, p.Size).ToArray();
                if (nalLen == 0)
                {
                    nalLen = DetectNalLengthSize(frameBytes);
                    Log.Info($"block header={hdr} bytes, NAL length size={nalLen}, first AU NAL types=[{string.Join(",", NalTypes(frameBytes, nalLen))}]");
                }
                var annexB = ToAnnexB(frameBytes, nalLen);
                var sample = MediaStreamSample.CreateFromBuffer(annexB.AsBuffer(), p.Pts);
                sample.KeyFrame = p.Key;
                sample.Duration = frame;
                if (p.Dts is { } dts) sample.DecodeTimestamp = dts;
                e.Request.Sample = sample;
                if (next < 3 || next % 240 == 0)
                    Log.Info($"sample {next} pts={p.Pts} key={p.Key} bytes={annexB.Length} types=[{string.Join(",", NalTypes(frameBytes, nalLen).Distinct())}]");
                next++;
            }
            catch (Exception ex)
            {
                Log.Error($"sample {next} failed: 0x{ex.HResult:X8} {ex.Message}");
                e.Request.Sample = null;
            }
            finally { deferral.Complete(); }
        };

        return MediaSource.CreateFromMediaStreamSource(mss);
    }

    // The exact attribute set (with original value types) MF's MP4 source produced for the passing clip.
    static async Task<VideoEncodingProperties> ReferencePropsAsync(string mp4)
    {
        var src = MediaSource.CreateFromStorageFile(await StorageFile.GetFileFromPathAsync(Path.GetFullPath(mp4)));
        await src.OpenAsync();
        var item = new MediaPlaybackItem(src);
        if (item.VideoTracks.Count == 0)
        {
            var tcs = new TaskCompletionSource();
            item.VideoTracksChanged += (s, _) => { if (s.VideoTracks.Count > 0) tcs.TrySetResult(); };
            await Task.WhenAny(tcs.Task, Task.Delay(10_000));
        }
        if (item.VideoTracks.Count == 0) throw new InvalidOperationException("reference MP4 exposed no video track");
        var p = item.VideoTracks[0].GetEncodingProperties();
        Log.Info($"reference {Path.GetFileName(mp4)}: {p.Properties.Count} attributes");
        return p;
    }

    static VideoEncodingProperties BuildProps(VideoEncodingProperties r, string mode, IReadOnlyCollection<Guid> drop, IReadOnlyCollection<Guid> extraKeep)
    {
        var p = VideoEncodingProperties.CreateHevc();
        p.Width = r.Width;
        p.Height = r.Height;
        p.FrameRate.Numerator = r.FrameRate.Numerator;
        p.FrameRate.Denominator = r.FrameRate.Denominator;
        p.Bitrate = r.Bitrate;
        p.ProfileId = r.ProfileId;
        foreach (var kv in r.Properties)
        {
            bool keep = mode == "plain" ? PlainKeep.Contains(kv.Key) || extraKeep.Contains(kv.Key) : !drop.Contains(kv.Key);
            if (!keep) continue;
            try { p.Properties[kv.Key] = kv.Value; }
            catch (Exception ex) { Log.Warn($"could not copy {Names.Attribute(kv.Key)}: {ex.Message}"); }
        }
        return p;
    }

    static List<Packet> LoadIndex(string path)
    {
        using var doc = JsonDocument.Parse(File.ReadAllText(path));
        var list = new List<Packet>();
        foreach (var e in doc.RootElement.GetProperty("packets").EnumerateArray())
        {
            static string? S(JsonElement e, string n) => e.TryGetProperty(n, out var v) ? v.ToString() : null;
            var dts = S(e, "dts_time");
            list.Add(new Packet(
                long.Parse(S(e, "pos")!),
                int.Parse(S(e, "size")!),
                TimeSpan.FromSeconds(double.Parse(S(e, "pts_time")!, System.Globalization.CultureInfo.InvariantCulture)),
                dts is null or "N/A" ? null : TimeSpan.FromSeconds(double.Parse(dts, System.Globalization.CultureInfo.InvariantCulture)),
                S(e, "flags")?.StartsWith('K') == true));
        }
        return list;
    }

    internal static async Task<byte[]> FetchAsync(string url, long pos, int length)
    {
        if (!url.StartsWith("http", StringComparison.OrdinalIgnoreCase))
        {
            await using var fs = new FileStream(url, FileMode.Open, FileAccess.Read, FileShare.Read);
            fs.Position = pos;
            var buf = new byte[Math.Min(length, fs.Length - pos)];
            await fs.ReadExactlyAsync(buf);
            return buf;
        }
        for (int attempt = 1; ; attempt++)
        {
            try
            {
                using var req = new HttpRequestMessage(HttpMethod.Get, url);
                req.Headers.Range = new System.Net.Http.Headers.RangeHeaderValue(pos, pos + length - 1);
                using var resp = await Http.SendAsync(req);
                resp.EnsureSuccessStatusCode();
                return await resp.Content.ReadAsByteArrayAsync();
            }
            catch (Exception ex) when (attempt < 3)
            {
                Log.Warn($"range {pos}+{length} attempt {attempt} failed: {ex.Message}; retrying");
            }
        }
    }

    // Matroska SimpleBlock/Block header: track number (EBML vint) + int16 timecode + flags byte.
    static int BlockHeaderLength(byte[] b)
    {
        int vint = 1;
        while (vint <= 8 && (b[0] & (0x80 >> (vint - 1))) == 0) vint++;
        int flags = b[vint + 2];
        if ((flags & 0x06) != 0) throw new InvalidDataException($"laced video block (flags 0x{flags:X2}) not supported");
        return vint + 3;
    }

    static int DetectNalLengthSize(byte[] d)
    {
        foreach (var n in new[] { 4, 2, 1 })
            if (Chains(d, n)) return n;
        throw new InvalidDataException("frame is not a clean chain of length-prefixed NALs");
    }

    static bool Chains(byte[] d, int n)
    {
        int i = 0;
        while (i + n <= d.Length)
        {
            int len = 0;
            for (int k = 0; k < n; k++) len = (len << 8) | d[i + k];
            i += n;
            if (len <= 0 || i + len > d.Length) return false;
            i += len;
        }
        return i == d.Length;
    }

    static IEnumerable<int> NalTypes(byte[] d, int n)
    {
        int i = 0;
        while (i + n < d.Length)
        {
            int len = 0;
            for (int k = 0; k < n; k++) len = (len << 8) | d[i + k];
            i += n;
            yield return (d[i] >> 1) & 0x3f;
            i += len;
        }
    }

    static byte[] ToAnnexB(byte[] d, int n)
    {
        using var ms = new MemoryStream(d.Length + 64);
        int i = 0;
        while (i + n <= d.Length)
        {
            int len = 0;
            for (int k = 0; k < n; k++) len = (len << 8) | d[i + k];
            i += n;
            if (len <= 0 || i + len > d.Length) throw new InvalidDataException($"bad NAL length {len} at {i}");
            ms.Write(StartCode);
            ms.Write(d, i, len);
            i += len;
        }
        return ms.ToArray();
    }
}
