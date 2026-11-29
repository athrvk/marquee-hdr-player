using System.Globalization;
using System.Runtime.InteropServices.WindowsRuntime;
using System.Text.Json;
using Windows.Media.Core;
using Windows.Media.MediaProperties;
using Windows.Media.Playback;
using Windows.Storage;

namespace DvSpike;

/// E-AC-3 track from an MKV, handed to MF still compressed so the Dolby DD+ decoder MFT (with JOC) does the decoding.
/// Packets come from an ffprobe index (stream + packets json). Laced blocks (several frames per Matroska block,
/// which mkvmerge produces for audio) show up as packets sharing one pos; they become one sample.
sealed class AudioFeed
{
    sealed record Unit(long Pos, int Size, TimeSpan Pts, int Frames);

    readonly List<Unit> _units;
    int _next;

    public AudioStreamDescriptor Descriptor { get; }
    public TimeSpan LastPts => _units[^1].Pts;

    AudioFeed(List<Unit> units, AudioStreamDescriptor descriptor) { _units = units; Descriptor = descriptor; }

    public static async Task<AudioFeed> CreateAsync(string indexPath, string? referenceMp4)
    {
        using var doc = JsonDocument.Parse(File.ReadAllText(indexPath));
        var root = doc.RootElement;
        var stream = root.GetProperty("streams")[0];
        uint channels = uint.Parse(stream.GetProperty("channels").ToString());
        uint rate = uint.Parse(stream.GetProperty("sample_rate").GetString()!);
        uint bitrate = stream.TryGetProperty("bit_rate", out var br) ? uint.Parse(br.GetString()!) : 640_000;
        string codec = stream.GetProperty("codec_name").GetString()!;

        var units = new List<Unit>();
        foreach (var p in root.GetProperty("packets").EnumerateArray())
        {
            long pos = long.Parse(p.GetProperty("pos").GetString()!);
            int size = int.Parse(p.GetProperty("size").GetString()!);
            var pts = TimeSpan.FromSeconds(double.Parse(p.GetProperty("pts_time").GetString()!, CultureInfo.InvariantCulture));
            if (units.Count > 0 && units[^1].Pos == pos)
                units[^1] = units[^1] with { Size = units[^1].Size + size, Frames = units[^1].Frames + 1 };
            else
                units.Add(new Unit(pos, size, pts, 1));
        }
        int laced = units.Count(u => u.Frames > 1);
        Log.Info($"audio index: {codec} ch={channels} rate={rate} bitrate={bitrate}, {units.Count} blocks ({laced} laced), last pts={units[^1].Pts}");

        var props = new AudioEncodingProperties
        {
            Subtype = codec == "ac3" ? MediaEncodingSubtypes.Ac3 : MediaEncodingSubtypes.Eac3,
            ChannelCount = channels,
            SampleRate = rate,
            Bitrate = bitrate,
        };
        if (referenceMp4 is not null)
        {
            var reference = await ReferenceAudioPropsAsync(referenceMp4);
            foreach (var kv in reference.Properties)
            {
                try { props.Properties[kv.Key] = kv.Value; }
                catch (Exception ex) { Log.Warn($"could not copy audio {Names.Attribute(kv.Key)}: {ex.Message}"); }
            }
        }
        Log.Section("audio descriptor handed to MediaStreamSource");
        Log.Info($"subtype={Names.Subtype(props.Subtype)} ch={props.ChannelCount} rate={props.SampleRate} bitrate={props.Bitrate}");
        foreach (var kv in props.Properties)
            Log.Info($"  set {Names.Attribute(kv.Key)} ({kv.Value?.GetType().Name}) = {Names.Value(kv.Value)}");

        return new AudioFeed(units, new AudioStreamDescriptor(props));
    }

    public async Task<MediaStreamSample?> NextAsync(string source)
    {
        if (_next >= _units.Count) { Log.Info("audio end of index"); return null; }
        var u = _units[_next];
        // Slack for the block header plus lace sizes (Xiph lacing spends ~size/255 bytes per frame).
        var raw = await MssSpike.FetchAsync(source, u.Pos, u.Size + 64 + u.Frames * (u.Size / u.Frames / 255 + 2));
        int start = FindPayloadStart(raw, u.Size);
        var payload = raw.AsSpan(start, u.Size).ToArray();
        var sample = MediaStreamSample.CreateFromBuffer(payload.AsBuffer(), u.Pts);
        sample.KeyFrame = true;
        sample.Duration = _next + 1 < _units.Count ? _units[_next + 1].Pts - u.Pts : TimeSpan.FromMilliseconds(32 * u.Frames);
        if (_next < 3 || _next % 500 == 0)
            Log.Info($"audio sample {_next} pts={u.Pts} frames={u.Frames} bytes={payload.Length} offset={start} dur={sample.Duration.TotalMilliseconds:F0}ms");
        _next++;
        return sample;
    }

    /// Skip the Matroska block header (track vint + int16 timecode + flags) and, for laced blocks, the lace sizes:
    /// the payload starts where a chain of (E-)AC-3 sync frames covers exactly `size` bytes.
    static int FindPayloadStart(byte[] b, int size)
    {
        int vint = 1;
        while (vint <= 8 && (b[0] & (0x80 >> (vint - 1))) == 0) vint++;
        int hdr = vint + 3;
        if ((b[vint + 2] & 0x06) == 0) return hdr;
        for (int s = hdr; s + size <= b.Length; s++)
            if (ChainsExactly(b, s, size)) return s;
        throw new InvalidDataException("laced audio block: no sync-frame chain found");
    }

    static bool ChainsExactly(byte[] b, int start, int size)
    {
        int i = start, end = start + size;
        while (i < end)
        {
            if (i + 6 > b.Length || b[i] != 0x0B || b[i + 1] != 0x77) return false;
            int len = FrameBytes(b, i);
            if (len <= 0) return false;
            i += len;
        }
        return i == end;
    }

    /// E-AC-3: bsid > 10, frmsiz in bytes 2-3 (11 bits) -> (frmsiz + 1) words. AC-3: fscod + frmsizecod table.
    static int FrameBytes(byte[] b, int i)
    {
        int bsid = b[i + 5] >> 3;
        if (bsid > 10) return (((b[i + 2] & 0x07) << 8 | b[i + 3]) + 1) * 2;
        int fscod = b[i + 4] >> 6, frmsizecod = b[i + 4] & 0x3f;
        if (fscod == 3 || frmsizecod > 37) return -1;
        int[] kbps = [32, 40, 48, 56, 64, 80, 96, 112, 128, 160, 192, 224, 256, 320, 384, 448, 512, 576, 640];
        int rateKbps = kbps[frmsizecod / 2];
        return fscod switch
        {
            0 => rateKbps * 4,                                // 48 kHz: 2 * rate words
            1 => (rateKbps * 320 / 147 + (frmsizecod & 1)) * 2, // 44.1 kHz
            _ => rateKbps * 6,                                // 32 kHz
        };
    }

    static async Task<AudioEncodingProperties> ReferenceAudioPropsAsync(string mp4)
    {
        var src = MediaSource.CreateFromStorageFile(await StorageFile.GetFileFromPathAsync(Path.GetFullPath(mp4)));
        await src.OpenAsync();
        var item = new MediaPlaybackItem(src);
        if (item.AudioTracks.Count == 0)
        {
            var tcs = new TaskCompletionSource();
            item.AudioTracksChanged += (s, _) => { if (s.AudioTracks.Count > 0) tcs.TrySetResult(); };
            await Task.WhenAny(tcs.Task, Task.Delay(10_000));
        }
        if (item.AudioTracks.Count == 0) throw new InvalidOperationException("reference MP4 exposed no audio track");
        var p = item.AudioTracks[0].GetEncodingProperties();
        Log.Info($"audio reference {Path.GetFileName(mp4)}: {p.Properties.Count} attributes");
        return p;
    }
}
