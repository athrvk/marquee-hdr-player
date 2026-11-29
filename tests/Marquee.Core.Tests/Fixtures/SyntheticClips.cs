using System.Diagnostics;

namespace Marquee.Core.Tests.Fixtures;

/// <summary>
/// Generates small test clips with the ffmpeg CLI, once per test run, into a temp folder.
/// The ffmpeg path comes from <c>MARQUEE_FFMPEG</c>, falling back to <c>ffmpeg</c> on PATH.
/// Video clips are encoded without B-frames and with closed GOPs (a keyframe every 2 s), so
/// packets arrive in presentation order and seeking has deterministic keyframes at 0, 2, 4, 6 s.
/// </summary>
public static class SyntheticClips
{
    public const string MissingFfmpegMessage =
        "ffmpeg not found: set MARQUEE_FFMPEG to an ffmpeg executable or put ffmpeg on PATH.";

    private const string Video =
        "-f lavfi -i testsrc2=size=320x240:rate=24:duration=8";

    private const string Sine440 = "-f lavfi -i sine=frequency=440:sample_rate=48000:duration=8";
    private const string Sine880 = "-f lavfi -i sine=frequency=880:sample_rate=48000:duration=8";

    private const string GopEvery2s = "-g 48 -keyint_min 48";

    private static readonly Lazy<string?> FfmpegPathLazy = new(ResolveFfmpeg);
    private static readonly Lazy<string> Folder = new(CreateFolder);

    private static readonly Lazy<string> HevcEac3 = new(() => Generate("hevc-eac3.mkv", subs =>
        $"{Video} {Sine440} {Sine880} -i \"{subs}\" " +
        "-filter_complex \"[1:a]aformat=sample_fmts=fltp:channel_layouts=5.1(side)[a0];" +
        "[2:a]aformat=sample_fmts=fltp:channel_layouts=stereo[a1]\" " +
        "-map 0:v -map \"[a0]\" -map \"[a1]\" -map 3:s " +
        $"-c:v libx265 -preset ultrafast -pix_fmt yuv420p {GopEvery2s} " +
        "-x265-params keyint=48:min-keyint=48:scenecut=0:open-gop=0:bframes=0:log-level=error " +
        "-c:a:0 eac3 -b:a:0 384k -c:a:1 ac3 -b:a:1 192k -c:s srt " +
        "-metadata:s:a:0 language=eng -metadata:s:a:1 language=rus -metadata:s:s:0 language=spa " +
        "-disposition:v:0 default -disposition:a:0 default -disposition:a:1 0 -disposition:s:0 forced " +
        "-t 8"));

    private static readonly Lazy<string> H264Aac = new(() => Generate("h264-aac.mp4", _ =>
        $"{Video} {Sine440} " +
        "-filter_complex \"[1:a]aformat=sample_fmts=fltp:channel_layouts=stereo[a0]\" " +
        "-map 0:v -map \"[a0]\" " +
        $"-c:v libx264 -preset ultrafast -pix_fmt yuv420p -bf 0 {GopEvery2s} -sc_threshold 0 " +
        "-c:a aac -b:a 128k -t 8"));

    // B-frames (bf 3): the muxer writes an edit list, so the first DTS is negative while the first PTS is 0.
    private static readonly Lazy<string> H264Bframes = new(() => Generate("h264-bframes.mp4", _ =>
        $"{Video} {Sine440} " +
        "-filter_complex \"[1:a]aformat=sample_fmts=fltp:channel_layouts=stereo[a0]\" " +
        "-map 0:v -map \"[a0]\" " +
        $"-c:v libx264 -preset ultrafast -pix_fmt yuv420p -bf 3 {GopEvery2s} -sc_threshold 0 " +
        "-c:a aac -b:a 128k -t 8"));

    private static readonly Lazy<string> HevcBframes = new(() => Generate("hevc-bframes.mkv", _ =>
        $"{Video} {Sine440} " +
        "-filter_complex \"[1:a]aformat=sample_fmts=fltp:channel_layouts=stereo[a0]\" " +
        "-map 0:v -map \"[a0]\" " +
        $"-c:v libx265 -preset ultrafast -pix_fmt yuv420p {GopEvery2s} " +
        "-x265-params keyint=48:min-keyint=48:scenecut=0:open-gop=0:bframes=3:log-level=error " +
        "-c:a aac -b:a 128k -t 8"));

    private static readonly Lazy<string> Eac3Only = new(() => Generate("eac3-only.mkv", _ =>
        $"{Sine440} " +
        "-filter_complex \"[0:a]aformat=sample_fmts=fltp:channel_layouts=5.1(side)[a0]\" " +
        "-map \"[a0]\" -c:a eac3 -b:a 384k -metadata:s:a:0 language=eng -disposition:a:0 default -t 8"));

    private const string HevcEncoder =
        $"-c:v libx265 -preset ultrafast -pix_fmt yuv420p {GopEvery2s} " +
        "-x265-params keyint=48:min-keyint=48:scenecut=0:open-gop=0:bframes=0:log-level=error";

    private static readonly Lazy<string> ManyTracks = new(() => Generate("many-tracks.mkv", subs =>
        $"{Video} {Sine440} -i \"{subs}\" " +
        "-filter_complex \"[1:a]aformat=sample_fmts=fltp:channel_layouts=stereo,asplit=7[a0][a1][a2][a3][a4][a5][a6]\" " +
        "-map 0:v -map \"[a0]\" -map \"[a1]\" -map \"[a2]\" -map \"[a3]\" -map \"[a4]\" -map \"[a5]\" -map \"[a6]\" " +
        "-map 2:s -map 2:s -map 2:s -map 2:s -map 2:s " +
        $"{HevcEncoder} " +
        "-c:a:0 ac3 -c:a:1 aac -c:a:2 eac3 -c:a:3 eac3 -c:a:4 ac3 -c:a:5 aac -c:a:6 eac3 -b:a 128k -c:s srt " +
        "-disposition:v:0 default " +
        "-disposition:a:0 0 -disposition:a:1 0 -disposition:a:2 0 -disposition:a:3 default " +
        "-disposition:a:4 0 -disposition:a:5 0 -disposition:a:6 0 " +
        "-disposition:s:0 0 -disposition:s:1 0 -disposition:s:2 0 -disposition:s:3 0 -disposition:s:4 0 " +
        "-t 8"));

    // PCM in 4 s frames: each audio block holds 4 s of sound, so the file carries audio in 4 s chunks
    // with 4 s of video between them.
    private static readonly Lazy<string> PoorlyInterleaved = new(() => Generate("poorly-interleaved.mkv", _ =>
        $"{Video} {Sine440} " +
        "-filter_complex \"[1:a]aformat=sample_fmts=s16:channel_layouts=stereo,asetnsamples=n=192000[a0]\" " +
        "-map 0:v -map \"[a0]\" " +
        $"{HevcEncoder} -c:a pcm_s16le " +
        "-max_interleave_delta 0 -cluster_time_limit 4000 -cluster_size_limit 4M -t 8"));

    private static readonly Lazy<string> Vp9 = new(() => Generate("vp9.mkv", _ =>
        "-f lavfi -i testsrc2=size=320x240:rate=24:duration=1 " +
        "-c:v libvpx-vp9 -deadline realtime -cpu-used 8 -t 1"));

    private static readonly Lazy<string> HevcOnly = new(() => Generate("hevc-only.mkv", _ =>
        $"{Video} -map 0:v {HevcEncoder} -an -t 8"));

    private static readonly Lazy<string> CoverPng = new(() => Generate("cover.png", _ =>
        "-f lavfi -i color=red:size=64x64 -frames:v 1"));

    private static readonly Lazy<string> AudioWithCover = new(() => Generate("audio-with-cover.mkv", _ =>
        $"{Sine440} " +
        "-filter_complex \"[0:a]aformat=sample_fmts=fltp:channel_layouts=stereo[a0]\" " +
        "-map \"[a0]\" -c:a eac3 -b:a 192k " +
        $"-attach \"{CoverPng.Value}\" -metadata:s:t mimetype=image/png -metadata:s:t filename=cover.png -t 8"));

    private static readonly Lazy<string> HevcDts = new(() => Generate("hevc-dts.mkv", _ =>
        $"{Video} {Sine440} " +
        "-filter_complex \"[1:a]aformat=sample_fmts=fltp:channel_layouts=5.1(side)[a0]\" " +
        "-map 0:v -map \"[a0]\" " +
        $"{HevcEncoder} -c:a dca -strict -2 -disposition:a:0 default -t 8"));

    // MPEG-TS: Annex-B video with Annex-B extradata, ADTS AAC, and a non-zero start time (about 1.4 s).
    private static readonly Lazy<string> HevcAacMpegTs = new(() => Generate("hevc-aac.ts", _ =>
        $"{Video} {Sine440} " +
        "-filter_complex \"[1:a]aformat=sample_fmts=fltp:channel_layouts=stereo[a0]\" " +
        "-map 0:v -map \"[a0]\" " +
        $"{HevcEncoder} -c:a aac -b:a 128k -t 8"));

    private static readonly Lazy<string> HevcEac3Long = new(() => Generate("hevc-eac3-60s.mkv", _ =>
        "-f lavfi -i testsrc2=size=320x240:rate=24:duration=60 " +
        "-f lavfi -i sine=frequency=440:sample_rate=48000:duration=60 " +
        "-filter_complex \"[1:a]aformat=sample_fmts=fltp:channel_layouts=stereo[a0]\" " +
        "-map 0:v -map \"[a0]\" " +
        $"{HevcEncoder} -c:a eac3 -b:a 192k -disposition:a:0 default -t 60"));

    // The audio track stops at 15 s while the video runs on to 45 s.
    private static readonly Lazy<string> ShortAudio = new(() => Generate("short-audio.mkv", _ =>
        "-f lavfi -i testsrc2=size=320x240:rate=24:duration=45 " +
        "-f lavfi -i sine=frequency=440:sample_rate=48000:duration=15 " +
        "-filter_complex \"[1:a]aformat=sample_fmts=fltp:channel_layouts=stereo[a0]\" " +
        "-map 0:v -map \"[a0]\" " +
        $"{HevcEncoder} -c:a eac3 -b:a 192k -t 45"));

    // Pass 1: audio timestamps shifted 12 s later and interleaved perfectly by timestamp (max_interleave_delta 0, so
    // the muxer's default 10 s limit does not cap the shift), which stores audio for time T next to video for T + 12 s.
    private static readonly Lazy<string> LaggingAudioShifted = new(() => Generate("lagging-audio-shifted.mkv", _ =>
        "-f lavfi -i testsrc2=size=320x240:rate=24:duration=30 " +
        "-f lavfi -i sine=frequency=440:sample_rate=48000:duration=30 " +
        "-filter_complex \"[1:a]aformat=sample_fmts=fltp:channel_layouts=stereo[a0]\" " +
        "-map 0:v -map \"[a0]\" " +
        $"{HevcEncoder} -c:a eac3 -b:a 192k " +
        "-bsf:a setts=ts=TS+12/TB -max_interleave_delta 0"));

    // Pass 2: copy in file order, shifting the audio back to its true time; a 1 us interleave delta keeps the
    // muxer from re-sorting, so the audio stays 12 s behind the video in the file.
    private static readonly Lazy<string> LaggingAudio = new(() => Generate("lagging-audio.mkv", _ =>
        $"-i \"{LaggingAudioShifted.Value}\" -map 0 -c copy -bsf:a setts=ts=TS-12/TB -max_interleave_delta 1"));

    /// <summary>The resolved ffmpeg executable, or null when none is available.</summary>
    public static string? FfmpegPath => FfmpegPathLazy.Value;

    /// <summary>HEVC 320x240 24 fps + E-AC-3 5.1(side) eng default + AC-3 stereo rus + SRT spa forced, 8 s.</summary>
    public static string HevcEac3Mkv() => HevcEac3.Value;

    /// <summary>H.264 320x240 24 fps + AAC stereo in MP4, 8 s.</summary>
    public static string H264AacMp4() => H264Aac.Value;

    /// <summary>H.264 320x240 24 fps with 3 B-frames + AAC stereo in MP4 (edit list: first DTS negative), 8 s.</summary>
    public static string H264BframesMp4() => H264Bframes.Value;

    /// <summary>HEVC 320x240 24 fps with bframes=3 + AAC stereo in MKV (no container DTS), 8 s.</summary>
    public static string HevcBframesMkv() => HevcBframes.Value;

    /// <summary>E-AC-3 5.1(side) only, eng default, in MKV, 8 s.</summary>
    public static string Eac3OnlyMkv() => Eac3Only.Value;

    /// <summary>
    /// HEVC 320x240 24 fps + 7 stereo audio tracks (ac3, aac, eac3, eac3 default, ac3, aac, eac3) + 5 SRT tracks, 8 s.
    /// Stream indices: video 0, audio 1-7 (the default is index 4), subtitles 8-12.
    /// </summary>
    public static string ManyTracksMkv() => ManyTracks.Value;

    /// <summary>HEVC 320x240 24 fps + PCM s16le stereo in 4 s blocks (audio muxed in 4 s chunks), 8 s.</summary>
    public static string PoorlyInterleavedMkv() => PoorlyInterleaved.Value;

    /// <summary>VP9 320x240 24 fps in MKV, 1 s (a video codec Windows playback does not get from Marquee).</summary>
    public static string Vp9Mkv() => Vp9.Value;

    /// <summary>HEVC 320x240 24 fps only (no audio), in MKV, 8 s.</summary>
    public static string HevcOnlyMkv() => HevcOnly.Value;

    /// <summary>E-AC-3 stereo plus a PNG cover attachment (FFmpeg shows it as an attached-picture video stream), 8 s.</summary>
    public static string AudioWithCoverMkv() => AudioWithCover.Value;

    /// <summary>HEVC 320x240 24 fps + DTS 5.1(side) 48 kHz in MKV, 8 s.</summary>
    public static string HevcDtsMkv() => HevcDts.Value;

    /// <summary>HEVC 320x240 24 fps + AAC (ADTS) stereo in MPEG-TS, 8 s, starting at about 1.4 s.</summary>
    public static string HevcAacTs() => HevcAacMpegTs.Value;

    /// <summary>HEVC 320x240 24 fps (a keyframe every 2 s) + E-AC-3 stereo, both 60 s, in MKV: for seeking.</summary>
    public static string HevcEac3LongMkv() => HevcEac3Long.Value;

    /// <summary>HEVC 320x240 24 fps for 45 s + E-AC-3 stereo that ends at 15 s, in MKV.</summary>
    public static string ShortAudioMkv() => ShortAudio.Value;

    /// <summary>
    /// HEVC 320x240 24 fps + E-AC-3 stereo, both 30 s, in MKV with the audio muxed about 12 s behind its video in
    /// file order (audio for time T sits next to video for T + 12 s), so the audio's tail comes after the video ends.
    /// </summary>
    public static string LaggingAudioMkv() => LaggingAudio.Value;

    private static string Generate(string fileName, Func<string, string> buildInputsAndOutputArgs)
    {
        var ffmpeg = FfmpegPath ?? throw new InvalidOperationException(MissingFfmpegMessage);
        var folder = Folder.Value;
        var subs = Path.Combine(folder, "subs.srt");
        var output = Path.Combine(folder, fileName);
        var temp = Path.Combine(folder, $"{Path.GetFileNameWithoutExtension(fileName)}.{Guid.NewGuid():N}{Path.GetExtension(fileName)}");

        var args = $"-y -hide_banner -loglevel error -nostdin {buildInputsAndOutputArgs(subs)} \"{temp}\"";
        var psi = new ProcessStartInfo(ffmpeg, args)
        {
            RedirectStandardError = true,
            RedirectStandardOutput = true,
            UseShellExecute = false,
            CreateNoWindow = true,
        };
        using var process = Process.Start(psi) ?? throw new InvalidOperationException("could not start ffmpeg");
        var stdoutTask = process.StandardOutput.ReadToEndAsync();
        var stderr = process.StandardError.ReadToEnd();
        stdoutTask.Wait();
        process.WaitForExit();
        if (process.ExitCode != 0 || !File.Exists(temp))
        {
            TryDelete(temp);
            throw new InvalidOperationException($"ffmpeg failed generating {fileName} (exit {process.ExitCode}): {stderr}");
        }

        File.Move(temp, output, overwrite: true);
        return output;
    }

    private static string CreateFolder()
    {
        var folder = Path.Combine(Path.GetTempPath(), "marquee-test-clips");
        Directory.CreateDirectory(folder);
        File.WriteAllText(Path.Combine(folder, "subs.srt"),
            "1\r\n00:00:00,500 --> 00:00:02,000\r\nHola\r\n\r\n" +
            "2\r\n00:00:04,000 --> 00:00:06,000\r\nAdios\r\n");
        return folder;
    }

    private static string? ResolveFfmpeg()
    {
        var fromEnv = Environment.GetEnvironmentVariable("MARQUEE_FFMPEG");
        if (!string.IsNullOrWhiteSpace(fromEnv) && File.Exists(fromEnv)) return fromEnv;

        var exe = OperatingSystem.IsWindows() ? "ffmpeg.exe" : "ffmpeg";
        var path = Environment.GetEnvironmentVariable("PATH") ?? "";
        foreach (var dir in path.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
        {
            try
            {
                var candidate = Path.Combine(dir.Trim().Trim('"'), exe);
                if (File.Exists(candidate)) return candidate;
            }
            catch (ArgumentException)
            {
                // Malformed PATH entry; ignore it.
            }
        }
        return null;
    }

    private static void TryDelete(string path)
    {
        try { File.Delete(path); } catch (IOException) { } catch (UnauthorizedAccessException) { }
    }
}

/// <summary>A fact that is skipped, with a clear message, when no ffmpeg CLI is available.</summary>
public sealed class FfmpegFactAttribute : FactAttribute
{
    public FfmpegFactAttribute()
    {
        if (SyntheticClips.FfmpegPath is null) Skip = SyntheticClips.MissingFfmpegMessage;
    }
}
