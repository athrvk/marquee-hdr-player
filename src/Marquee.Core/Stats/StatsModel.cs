using System.Globalization;
using System.Text;
using Marquee.Core.Demux;
using Marquee.Core.Logging;
using Marquee.Core.Screen;
using Marquee.Core.Sync;

namespace Marquee.Core.Stats;

public sealed record StatsRow(string Label, string Value);

/// <summary>
/// The stats-for-nerds model: turns a once-a-second <see cref="StatsInput"/> into labelled rows plus two 60-sample
/// rings (download speed, buffer ahead), and into masked debug text. Pure logic; time comes from the injected clock.
/// </summary>
public sealed class StatsModel(TimeProvider clock)
{
    public const int RingLength = 60;

    private const string Dash = "—";
    private static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

    private long? _lastBytes;
    private DateTimeOffset _lastBytesAt;
    private double? _lastSpeed;

    public IReadOnlyList<StatsRow> Rows { get; private set; } = [];
    public SampleRing Speed { get; } = new(RingLength);
    public SampleRing Buffer { get; } = new(RingLength);

    public void Reset()
    {
        Speed.Clear();
        Buffer.Clear();
        _lastBytes = null;
        _lastSpeed = null;
        Rows = [];
    }

    public void Tick(StatsInput input)
    {
        var now = clock.GetUtcNow();
        var kind = SourceKind(input.Location);
        var videoAhead = input.VideoAhead is TimeSpan va ? (va < TimeSpan.Zero ? TimeSpan.Zero : va) : (TimeSpan?)null;

        if (input.BytesDelivered is not long bytes)
        {
            _lastBytes = null; // no counter this tick: no stale speed, no delta against an old baseline later
            _lastSpeed = null;
        }
        else
        {
            if (_lastBytes is long prev && bytes >= prev)
            {
                var seconds = (now - _lastBytesAt).TotalSeconds;
                if (seconds > 0)
                {
                    _lastSpeed = (bytes - prev) / seconds;
                    Speed.Add(_lastSpeed.Value);
                }
            }
            else if (_lastBytes is long)
            {
                _lastSpeed = null; // the counter went backwards: a new source, restart the baseline
            }
            _lastBytes = bytes;
            _lastBytesAt = now;
        }

        if (videoAhead is TimeSpan ahead) Buffer.Add(ahead.TotalSeconds);

        var speedText = kind == "File" || _lastSpeed is null
            ? Dash
            : string.Create(Inv, $"{_lastSpeed.Value / 1_000_000:0.0} MB/s");

        Rows =
        [
            new("Video", VideoRow(input.Video)),
            new("Frames", input.ViewportWidth > 0 && input.ViewportHeight > 0
                ? string.Create(Inv, $"viewport {input.ViewportWidth}×{input.ViewportHeight}") : Dash),
            new("Dolby", DolbyRow(input)),
            new("Colour", ColourRow(input)),
            new("Audio", AudioRow(input)),
            new("Volume", input.Muted
                ? string.Create(Inv, $"{input.VolumePercent} % · muted")
                : string.Create(Inv, $"{input.VolumePercent} % · not muted")),
            new("Subtitles", SubtitleRow(input)),
            new("Sync", SyncRow(input.Sync)),
            new("Source", SourceRow(kind, input.Retries)),
            new("Speed", speedText),
            new("Read-ahead", kind == "File" ? Dash : ReadAheadRow(input)),
            new("Buffer", videoAhead is TimeSpan b ? string.Create(Inv, $"{b.TotalSeconds:0.0} s") : Dash),
            new("Position", PositionRow(input)),
            new("Chapter", input.Chapter is { } c ? string.Create(Inv, $"{c.Number} / {c.Count} · {c.Title}") : Dash),
        ];
    }

    public string DebugText(string version, string? userProfile)
    {
        var sb = new StringBuilder();
        foreach (var row in Rows)
            sb.AppendLine(LogMasker.Mask($"{row.Label,-10} {row.Value}", userProfile));
        sb.AppendLine(LogMasker.Mask($"Marquee {version}", userProfile));
        sb.AppendLine(LogMasker.Mask(clock.GetLocalNow().ToString("yyyy-MM-dd HH:mm:ss", Inv), userProfile));
        return sb.ToString();
    }

    private static string SourceKind(string? location)
    {
        if (string.IsNullOrWhiteSpace(location)) return Dash;
        if (Uri.TryCreate(location, UriKind.Absolute, out var uri) && (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps))
            return uri.Host == "127.0.0.1" && uri.Port == 11470 ? "Stremio" : "Web";
        return "File";
    }

    private static string SourceRow(string kind, int? retries) =>
        kind is "File" or Dash
            ? kind
            : retries is int r ? string.Create(Inv, $"{kind} · {r} {(r == 1 ? "retry" : "retries")}") : kind;

    private static string ReadAheadRow(StatsInput i)
    {
        if (i.ReadAheadBuffered is not long buffered || i.ReadAheadCapacity is not long cap) return Dash;
        return string.Create(Inv, $"{buffered / 1_048_576.0:0.0} / {cap / 1_048_576} MB");
    }

    private static string PositionRow(StatsInput i)
    {
        var total = i.Duration ?? TimeSpan.Zero;
        var text = CardModel.Elapsed(i.Position, total);
        if (CardModel.Total(total) is string t) text += " / " + t;
        return string.Create(Inv, $"{text} · seeks {i.Seeks}");
    }

    /// <summary>"audio −150 ms · subtitles +1.3 s": "—" for no audio offset, "off" for no subtitles, a state in brackets while it waits.</summary>
    private static string SyncRow(SyncStats? s)
    {
        if (s is null) return Dash;
        string audio = s.Audio is not { } a ? Dash
            : SyncText.AudioDisplay(a) + s.AudioState switch
            {
                AudioSyncState.Applying => " (applying)",
                AudioSyncState.OnPlay => " (on Play)",
                AudioSyncState.NextSeek => " (next seek)",
                AudioSyncState.NextItem => " (next item)",
                _ => "",
            };
        return $"audio {audio} · subtitles {(s.Subtitle is { } t ? SyncText.SubtitleDisplay(t) : "off")}";
    }

    private static string SubtitleRow(StatsInput i)
    {
        if (i.Subtitle is null) return "Off";
        var parts = new List<string> { i.Subtitle.Label };
        if (i.SubtitleCodec is { Length: > 0 } c) parts.Add(SubtitleCodecName(c));
        parts.Add(i.Subtitle.IsFile ? "file" : "embedded");
        return string.Join(" · ", parts);
    }

    private static string VideoRow(StreamInfo? v)
    {
        if (v is null) return Dash;
        var parts = new List<string>();
        var codec = VideoCodecName(v.CodecName);
        var profile = v.CodecName.Equals("hevc", StringComparison.OrdinalIgnoreCase)
            ? v.Profile switch { 1 => "Main", 2 => "Main 10", _ => null }
            : null;
        parts.Add(profile is null ? codec : codec + " " + profile);
        if (v.Width > 0 && v.Height > 0) parts.Add(string.Create(Inv, $"{v.Width}×{v.Height}"));
        if (v.FrameRate > 0) parts.Add(string.Create(Inv, $"{v.FrameRate:0.###} fps"));
        if (v.BitRate > 0) parts.Add(string.Create(Inv, $"{v.BitRate / 1_000_000.0:0.0} Mb/s"));
        return string.Join(" · ", parts);
    }

    private static string DolbyRow(StatsInput i)
    {
        var d = i.Video?.Dovi;
        if (d is null) return Dash;
        if (i.DvLayersDropped)
            return string.Create(Inv, $"Vision {d.Profile} · enhancement layer dropped (HDR10 base)");

        var version = d.Profile == 8 ? string.Create(Inv, $"{d.Profile}.{d.BlCompatibilityId}") : d.Profile.ToString(Inv);
        var text = string.Create(Inv, $"Vision {version} (level {d.Level})");
        var compat = d.BlCompatibilityId switch { 1 => "HDR10-compatible", 2 => "SDR-compatible", 4 => "HLG-compatible", _ => null };
        if (compat is not null && d.Profile == 8) text += ", " + compat;
        text += i.DvCodecString is not null ? " · tags on"
            : !i.DolbyVisionInstalled ? " · tags off (Dolby Vision Extensions missing)"
            : " · tags off";
        return text;
    }

    /// <summary>
    /// The transfer (PQ, HLG, else SDR; a stream presented as Dolby Vision, whose transfer is often unspecified, reads
    /// <c>Dolby Vision</c>, as <see cref="Display.HdrContent.IsHdr"/> counts it HDR), the primaries, and Windows HDR.
    /// </summary>
    private static string ColourRow(StatsInput i)
    {
        if (i.Video is null) return Dash;
        var parts = new List<string>
        {
            i.Video.ColorTransfer switch
            {
                16 => "PQ",
                18 => "HLG",
                _ when i.DvCodecString is not null => "Dolby Vision",
                _ => "SDR",
            },
        };
        var primaries = i.Video.ColorPrimaries switch { 9 => "BT.2020", 1 => "BT.709", _ => null };
        if (primaries is not null) parts.Add(primaries);
        parts.Add(i.HdrOn switch
        {
            true => "Windows HDR on" + (i.HdrSwitchedByMarquee ? " (auto)" : ""),
            false => "Windows HDR off",
            null => "Windows HDR " + Dash,
        });
        return string.Join(" · ", parts);
    }

    private static string AudioRow(StatsInput i)
    {
        if (i.Audio is null) return Dash;
        var a = i.Audio;
        var head = new List<string> { AudioCodecName(a.CodecName) };
        var layout = a.Channels switch { 1 => "1.0", 2 => "2.0", 6 => "5.1", 8 => "7.1", > 0 => string.Create(Inv, $"{a.Channels} ch"), _ => null };
        if (layout is not null) head.Add(layout);
        // E-AC-3 Atmos keeps its objects only when it goes to Windows compressed; FFmpeg's PCM decode is the bed alone.
        if (i.AudioTrack?.IsAtmos == true)
            head.Add(!a.CodecName.Equals("eac3", StringComparison.OrdinalIgnoreCase) ? "Atmos"
                : i.AudioCompressed ? "Atmos (JOC)" : "Atmos (JOC, bed only)");
        var parts = new List<string> { string.Join(' ', head) };
        var bitRate = i.AudioTrack?.BitRate > 0 ? i.AudioTrack.BitRate : a.BitRate;
        if (bitRate > 0) parts.Add(string.Create(Inv, $"{bitRate / 1000} kb/s"));
        // The route, short enough for the panel's value column: compressed E-AC-3 and AC-3 go to Dolby's decoder, other
        // compressed audio (AAC, MP3) to Windows' own; the rest FFmpeg decodes to PCM.
        var dolby = a.CodecName.Equals("eac3", StringComparison.OrdinalIgnoreCase) || a.CodecName.Equals("ac3", StringComparison.OrdinalIgnoreCase);
        parts.Add(i.AudioCompressed
            ? (i.DolbyDecoderPresent && dolby ? "Dolby decoder" : "Windows decoder")
            : "decoded to PCM");
        return string.Join(" · ", parts);
    }

    private static string VideoCodecName(string c) => c.ToLowerInvariant() switch
    {
        "hevc" => "HEVC", "h264" => "H.264", "av1" => "AV1", "vp9" => "VP9", _ => c.ToUpperInvariant(),
    };

    private static string AudioCodecName(string c) => c.ToLowerInvariant() switch
    {
        "eac3" => "E-AC-3", "ac3" => "AC-3", "truehd" => "TrueHD", "aac" => "AAC", "dts" or "dca" => "DTS",
        "flac" => "FLAC", "opus" => "Opus", _ => c.ToUpperInvariant(),
    };

    private static string SubtitleCodecName(string c) => c.ToLowerInvariant() switch
    {
        "subrip" or "srt" => "SRT", "ass" or "ssa" => "ASS", "webvtt" => "WebVTT", "mov_text" => "mov_text",
        "hdmv_pgs_subtitle" => "PGS", "dvd_subtitle" => "VobSub", _ => c.ToUpperInvariant(),
    };
}
