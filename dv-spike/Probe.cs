using System.Diagnostics;
using System.Text;
using Windows.Devices.Enumeration;
using Windows.Foundation.Collections;
using Windows.Media.Audio;
using Windows.Media.Core;
using Windows.Media.Devices;
using Windows.Media.MediaProperties;
using Windows.Media.Playback;

namespace DvSpike;

/// Everything we can observe about the pipeline from inside the process.
static class Probe
{
    public static void LogEnvironment()
    {
        Log.Section("environment");
        Log.Info($"os={Environment.OSVersion.Version} process={Environment.ProcessPath} x64={Environment.Is64BitProcess}");
        try { Log.Info($"packaged=yes family={Windows.ApplicationModel.Package.Current.Id.FamilyName}"); }
        catch { Log.Info("packaged=no (unpackaged Win32 process)"); }
    }

    // Which decoders Media Foundation can see from this (non-Store) process.
    public static async Task LogCodecsAsync()
    {
        var q = new CodecQuery();
        foreach (var (kind, label) in new[] { (CodecKind.Video, "video"), (CodecKind.Audio, "audio") })
        {
            try
            {
                var list = await q.FindAllAsync(kind, CodecCategory.Decoder, "");
                Log.Section($"{label} decoders ({list.Count})");
                foreach (var c in list)
                    Log.Info($"{c.DisplayName} | trusted={c.IsTrusted} | {string.Join(", ", c.Subtypes.Select(Names.Subtype))}");
            }
            catch (Exception ex) { Log.Warn($"{label} codec query failed: 0x{ex.HResult:X8} {ex.Message}"); }
        }
    }

    /// Logs every render endpoint; returns the one whose name contains `wanted` (null = system default).
    public static async Task<DeviceInformation?> LogAudioEndpointAsync(string? wanted = null)
    {
        Log.Section("audio endpoints");
        DeviceInformation? chosen = null;
        try
        {
            var defaultId = MediaDevice.GetDefaultAudioRenderId(AudioDeviceRole.Default);
            foreach (var d in await DeviceInformation.FindAllAsync(MediaDevice.GetAudioRenderSelector()))
            {
                bool pick = wanted is not null && chosen is null && d.Name.Contains(wanted, StringComparison.OrdinalIgnoreCase);
                if (pick) chosen = d;
                Log.Info($"render: {d.Name}{(d.Id == defaultId ? " [system default]" : "")}{(pick ? " [CHOSEN]" : "")}");
                LogSpatial(d.Id);
            }
            if (wanted is not null && chosen is null) Log.Warn($"no render device matching '{wanted}', using system default");
        }
        catch (Exception ex) { Log.Warn($"audio endpoint probe failed: 0x{ex.HResult:X8} {ex.Message}"); }
        return chosen;
    }

    static void LogSpatial(string id)
    {
        try
        {
            var cfg = SpatialAudioDeviceConfiguration.GetForDeviceId(id);
            Log.Info($"    spatial supported={cfg.IsSpatialAudioSupported} active={Names.Spatial(cfg.ActiveSpatialAudioFormat)} " +
                     $"atmos-for-headphones supported={cfg.IsSpatialAudioFormatSupported(SpatialAudioFormatSubtype.DolbyAtmosForHeadphones)}");
        }
        catch (Exception ex) { Log.Warn($"    spatial probe failed: 0x{ex.HResult:X8} {ex.Message}"); }
    }

    public static void LogVideoTracks(MediaPlaybackItem item)
    {
        for (int i = 0; i < item.VideoTracks.Count; i++)
        {
            try
            {
                var t = item.VideoTracks[i];
                var p = t.GetEncodingProperties();
                Log.Info($"video[{i}] subtype={Names.Subtype(p.Subtype)} {p.Width}x{p.Height} profile={p.ProfileId} " +
                         $"bitrate={p.Bitrate} fps={p.FrameRate.Numerator}/{p.FrameRate.Denominator} lang={t.Language} label={t.Label}");
                LogProps($"video[{i}]", p.Properties);
            }
            catch (Exception ex) { Log.Warn($"video[{i}] properties failed: 0x{ex.HResult:X8} {ex.Message}"); }
        }
    }

    public static void LogAudioTracks(MediaPlaybackItem item)
    {
        Log.Info($"audio tracks={item.AudioTracks.Count} selected={item.AudioTracks.SelectedIndex}");
        for (int i = 0; i < item.AudioTracks.Count; i++)
        {
            try
            {
                var t = item.AudioTracks[i];
                var p = t.GetEncodingProperties();
                Log.Info($"audio[{i}] subtype={Names.Subtype(p.Subtype)} ch={p.ChannelCount} rate={p.SampleRate} bits={p.BitsPerSample} " +
                         $"bitrate={p.Bitrate} spatial={p.IsSpatial} lang={t.Language} label={t.Label}");
                LogProps($"audio[{i}]", p.Properties);
            }
            catch (Exception ex) { Log.Warn($"audio[{i}] properties failed: 0x{ex.HResult:X8} {ex.Message}"); }
        }
    }

    static void LogProps(string prefix, MediaPropertySet props)
    {
        foreach (var kv in props)
            Log.Info($"  {prefix} {Names.Attribute(kv.Key)} = {Names.Value(kv.Value)}");
    }

    // Hard evidence of which decoders/sources actually ran: DLLs loaded into our own process.
    static readonly HashSet<string> SeenModules = new(StringComparer.OrdinalIgnoreCase);

    public static void LogNewMediaModules(string when)
    {
        try
        {
            using var p = Process.GetCurrentProcess();
            foreach (ProcessModule m in p.Modules)
            {
                var f = m.FileName ?? "";
                if (IsMediaModule(f) && SeenModules.Add(f)) Log.Info($"module loaded ({when}): {f}");
            }
        }
        catch (Exception ex) { Log.Warn($"module scan failed: {ex.Message}"); }
    }

    static bool IsMediaModule(string path)
    {
        var name = Path.GetFileName(path).ToLowerInvariant();
        return path.Contains("dolby", StringComparison.OrdinalIgnoreCase)
            || path.Contains(@"\WindowsApps\", StringComparison.OrdinalIgnoreCase)
            || name.StartsWith("mf") || name.StartsWith("msmpeg") || name.StartsWith("msaud")
            || name.Contains("hevc") || name.Contains("mkv") || name.Contains("dec")
            || name.Contains("dxva") || name.StartsWith("d3d11") || name.StartsWith("dxgi")
            || name.Contains("spatial") || name.Contains("audioses");
    }
}

static class Names
{
    const string FourCcSuffix = "-0000-0010-8000-00aa00389b71";

    static readonly Dictionary<Guid, string> KnownSubtypes = new()
    {
        [new("a7fb87af-2d02-42fb-a4d4-05cd93843bdd")] = "DolbyDDPlus(E-AC-3)",
        [new("e06d802c-db46-11cf-b4d1-00805f6cbbea")] = "DolbyAC3",
    };

    static readonly Dictionary<Guid, string> KnownAttributes = new()
    {
        [new("f7e34c9a-42e8-4714-b74b-cb29d72c35e5")] = "MF_MT_SUBTYPE",
        [new("48eba18e-f8c9-4687-bf11-0a74c9f96a8f")] = "MF_MT_MAJOR_TYPE",
        [new("1652c33d-d6b2-4012-b834-72030849a37d")] = "MF_MT_FRAME_SIZE",
        [new("c459a2e8-3d2c-4e44-b132-fee5156c7bb0")] = "MF_MT_FRAME_RATE",
        [new("5fb0fce9-be5c-4935-a811-ec838f8eed93")] = "MF_MT_TRANSFER_FUNCTION",
        [new("dbfbe4d7-0740-4ee0-8192-850ab0e21935")] = "MF_MT_VIDEO_PRIMARIES",
        [new("3e23d450-2c75-4d25-a00e-b91670d12327")] = "MF_MT_YUV_MATRIX",
        [new("c21b8ee5-b956-4071-8daf-325edf5cab11")] = "MF_MT_VIDEO_NOMINAL_RANGE",
        [new("e2724bb8-e676-4806-b4b2-a8d6efb44ccd")] = "MF_MT_INTERLACE_MODE",
        [new("ad76a80b-2d5c-4e0b-b375-64e520137036")] = "MF_MT_MPEG2_PROFILE",
        [new("96f66574-11c5-4015-8666-bff516436da7")] = "MF_MT_MPEG2_LEVEL",
        [new("3c036de7-3ad0-4c9e-9216-ee6d6ac21cb3")] = "MF_MT_MPEG_SEQUENCE_HEADER",
        [new("b6bc765f-4c3b-40a4-bd51-2535b66fe09d")] = "MF_MT_USER_DATA",
        [new("37e48bf5-645e-4c5b-89de-ada9e29b696a")] = "MF_MT_AUDIO_NUM_CHANNELS",
        [new("5faeeae7-0290-4c31-9e8a-c534f68d9dba")] = "MF_MT_AUDIO_SAMPLES_PER_SECOND",
        [new("55fb5765-644a-4caf-8479-938983bb1588")] = "MF_MT_AUDIO_CHANNEL_MASK",
        [new("f2deb57f-40fa-4764-aa33-ed4f2d1ff669")] = "MF_MT_AUDIO_BITS_PER_SAMPLE",
    };

    public static string Subtype(string s)
    {
        if (!Guid.TryParse(s, out var g)) return s;
        if (KnownSubtypes.TryGetValue(g, out var known)) return known;
        var str = g.ToString();
        if (str.EndsWith(FourCcSuffix))
        {
            var bytes = g.ToByteArray().Take(4).ToArray();
            uint code = BitConverter.ToUInt32(bytes);
            if (code < 0x10000) return $"wFormatTag 0x{code:X4}";
            var cc = Encoding.ASCII.GetString(bytes);
            if (cc.All(ch => ch >= 0x20 && ch < 0x7f)) return $"'{cc}'";
        }
        return "{" + str + "}";
    }

    public static string Attribute(Guid g) => KnownAttributes.TryGetValue(g, out var n) ? n : "{" + g + "}";

    public static string Value(object? v) => v switch
    {
        null => "null",
        byte[] b => $"bytes[{b.Length}] {Convert.ToHexString(b.AsSpan(0, Math.Min(b.Length, 96)))}{(b.Length > 96 ? "…" : "")}",
        Guid g => Subtype(g.ToString()),
        string s => s,
        Array a => "[" + string.Join(",", a.Cast<object>()) + "]",
        ulong u => $"{u} (hi={u >> 32}, lo={u & 0xffffffff})",
        _ => v.ToString() ?? "",
    };

    public static string Spatial(string format)
    {
        if (string.IsNullOrEmpty(format)) return "none";
        var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            [SpatialAudioFormatSubtype.WindowsSonic] = "WindowsSonic",
            [SpatialAudioFormatSubtype.DolbyAtmosForHeadphones] = "DolbyAtmosForHeadphones",
            [SpatialAudioFormatSubtype.DolbyAtmosForHomeTheater] = "DolbyAtmosForHomeTheater",
            [SpatialAudioFormatSubtype.DolbyAtmosForSpeakers] = "DolbyAtmosForSpeakers",
            [SpatialAudioFormatSubtype.DTSHeadphoneX] = "DTSHeadphoneX",
            [SpatialAudioFormatSubtype.DTSXUltra] = "DTSXUltra",
        };
        return map.TryGetValue(format, out var n) ? n : format;
    }
}
