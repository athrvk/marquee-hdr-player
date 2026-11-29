namespace DvSpike;

/// DvSpike.exe <source> [--fullscreen]
///   [--mss-index <ffprobe packets json>] [--mss-ref <reference mp4>] [--mss-mode full|plain] [--mss-drop guid,guid]
///   [--mss-codec <string>]   set (or override) the codec-string attribute, e.g. dvhe.08.06
sealed record SpikeOptions(
    string? Source,
    bool Fullscreen,
    string? MssIndex,
    string? MssRef,
    string MssMode,
    IReadOnlyCollection<Guid> MssDrop,
    string? MssCodec)
{
    /// Codec-string attribute MF's MP4 source sets for DV ('dvhe.08'); the bisect showed it alone gates the DV plugin.
    public static readonly Guid CodecStringAttribute = new("8437d4b9-d448-4fcd-9b6b-839bf96c7798");

    public bool UseMss => MssIndex is not null || MssAudioIndex is not null;

    /// --mss-audio-index: ffprobe packets json for the E-AC-3 track; fed compressed so MF picks the system decoder.
    /// --mss-audio-ref: copy the audio media-type attributes MF's MP4 source sets (e.g. the spatial flag) from this file.
    public string? MssAudioIndex { get; init; }
    public string? MssAudioRef { get; init; }

    /// Countdown before opening the source, so a person can be watching the monitor when the mode switches.
    public int DelaySeconds { get; init; }

    /// In "plain" mode, also copy these reference attributes (bisecting up from the minimal set).
    public IReadOnlyCollection<Guid> MssKeep { get; init; } = [];

    /// Render endpoint to play to (substring of its name), instead of the system default.
    public string? AudioDevice { get; init; }

    /// --ffmpeg: play through stock FFmpegInteropX. --ffmpeg-dv: same, plus DV tags set on its live descriptor.
    public bool UseFFmpeg { get; init; }
    public bool FFmpegDv { get; init; }

    public static SpikeOptions Parse(IEnumerable<string> args)
    {
        string? source = null, index = null, reference = null, codec = null;
        string mode = "full";
        var drop = new List<Guid>();
        var keep = new List<Guid>();
        bool fullscreen = false;
        int delay = 0;
        string? audioDevice = null;
        bool ffmpeg = false, ffmpegDv = false;
        string? audioIndex = null, audioRef = null;
        var a = args.ToList();
        for (int i = 0; i < a.Count; i++)
        {
            switch (a[i])
            {
                case "--fullscreen": fullscreen = true; break;
                case "--mss-index": index = a[++i]; break;
                case "--mss-ref": reference = a[++i]; break;
                case "--mss-mode": mode = a[++i]; break;
                case "--mss-drop": drop.AddRange(a[++i].Split(',', StringSplitOptions.RemoveEmptyEntries).Select(Guid.Parse)); break;
                case "--mss-codec": codec = a[++i]; break;
                case "--mss-keep": keep.AddRange(a[++i].Split(',', StringSplitOptions.RemoveEmptyEntries).Select(Guid.Parse)); break;
                case "--delay": delay = int.Parse(a[++i]); break;
                case "--audio-device": audioDevice = a[++i]; break;
                case "--ffmpeg": ffmpeg = true; break;
                case "--ffmpeg-dv": ffmpeg = true; ffmpegDv = true; break;
                case "--mss-audio-index": audioIndex = a[++i]; break;
                case "--mss-audio-ref": audioRef = a[++i]; break;
                default: source ??= a[i]; break;
            }
        }
        return new SpikeOptions(source, fullscreen, index, reference, mode, drop, codec) { DelaySeconds = delay, MssKeep = keep, AudioDevice = audioDevice, UseFFmpeg = ffmpeg, FFmpegDv = ffmpegDv, MssAudioIndex = audioIndex, MssAudioRef = audioRef };
    }
}
