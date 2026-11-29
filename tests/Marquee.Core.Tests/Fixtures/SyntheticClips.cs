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

    private static readonly Lazy<string> Eac3Only = new(() => Generate("eac3-only.mkv", _ =>
        $"{Sine440} " +
        "-filter_complex \"[0:a]aformat=sample_fmts=fltp:channel_layouts=5.1(side)[a0]\" " +
        "-map \"[a0]\" -c:a eac3 -b:a 384k -metadata:s:a:0 language=eng -disposition:a:0 default -t 8"));

    /// <summary>The resolved ffmpeg executable, or null when none is available.</summary>
    public static string? FfmpegPath => FfmpegPathLazy.Value;

    /// <summary>HEVC 320x240 24 fps + E-AC-3 5.1(side) eng default + AC-3 stereo rus + SRT spa forced, 8 s.</summary>
    public static string HevcEac3Mkv() => HevcEac3.Value;

    /// <summary>H.264 320x240 24 fps + AAC stereo in MP4, 8 s.</summary>
    public static string H264AacMp4() => H264Aac.Value;

    /// <summary>E-AC-3 5.1(side) only, eng default, in MKV, 8 s.</summary>
    public static string Eac3OnlyMkv() => Eac3Only.Value;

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
