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

    private static readonly Lazy<string> Titled = new(() => Generate("titled.mkv", _ =>
        $"{Sine440} " +
        "-filter_complex \"[0:a]aformat=sample_fmts=fltp:channel_layouts=5.1(side)[a0]\" " +
        "-map \"[a0]\" -c:a eac3 -b:a 384k -metadata:s:a:0 language=eng -disposition:a:0 default " +
        "-metadata title=\"Northbound S01E03 The Pass\" -t 8"));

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

    // Long-GOP MPEG-TS (a keyframe every 10 s, as broadcast and remux TS files often have): H.264 + ADTS AAC + DVB
    // subtitles, 60 s, starting at about 1.4 s. The subtitles come from a PGS .sup with an event every 4 s, each cleared
    // 1 s later; ffmpeg starts it at 0, and -fix_sub_duration makes it emit each event in time (else all but the first
    // are flushed at the end).
    private static readonly Lazy<string> LongGopSup = new(() =>
    {
        var sup = SubFile("long-gop.sup");
        var box = new PgsSup.Picture(100, 200, 120, 20, [(20, 1)]);
        var sets = Enumerable.Range(0, 15).SelectMany(i => new[]
        {
            PgsSup.DisplaySet.Show(TimeSpan.FromSeconds(2 + 4 * i), PgsSup.Palette, box),
            PgsSup.DisplaySet.Clear(TimeSpan.FromSeconds(3 + 4 * i), box),
        }).ToArray();
        File.WriteAllBytes(sup, PgsSup.Build(320, 240, sets));
        return sup;
    });

    private static string LongGopTs(string fileName, int bframes) => Generate(fileName, _ =>
        "-f lavfi -i testsrc2=size=320x240:rate=24:duration=60 " +
        "-f lavfi -i sine=frequency=440:sample_rate=48000:duration=60 " +
        $"-fix_sub_duration -i \"{LongGopSup.Value}\" " +
        "-filter_complex \"[1:a]aformat=sample_fmts=fltp:channel_layouts=stereo[a0]\" " +
        "-map 0:v -map \"[a0]\" -map 2:s " +
        $"-c:v libx264 -preset ultrafast -pix_fmt yuv420p -bf {bframes} -g 240 -keyint_min 240 -sc_threshold 0 " +
        "-c:a aac -b:a 128k -c:s dvbsub -t 60");

    private static readonly Lazy<string> H264LongGopMpegTs = new(() => LongGopTs("h264-aac-dvbsub-long-gop.ts", bframes: 0));

    // The same with 3 B-frames (closed GOPs): video packets come in decode order, and a keyframe's DTS is below its PTS.
    private static readonly Lazy<string> H264LongGopBframesMpegTs = new(() => LongGopTs("h264-bframes-aac-dvbsub-long-gop.ts", bframes: 3));

    // A TS that starts late, as a Blu-ray .m2ts, a broadcast capture or a cut does: timestamps from about 601.4 s.
    private static string LateStartTs(string fileName, int bframes) => Generate(fileName, _ =>
        "-f lavfi -i testsrc2=size=320x240:rate=24:duration=20 " +
        "-f lavfi -i sine=frequency=440:sample_rate=48000:duration=20 " +
        "-filter_complex \"[1:a]aformat=sample_fmts=fltp:channel_layouts=stereo[a0]\" " +
        "-map 0:v -map \"[a0]\" " +
        $"-c:v libx264 -preset ultrafast -pix_fmt yuv420p -bf {bframes} -g 240 -keyint_min 240 -sc_threshold 0 " +
        "-c:a aac -b:a 128k -output_ts_offset 600 -t 20");

    private static readonly Lazy<string> LateStartMpegTs = new(() => LateStartTs("late-start.ts", bframes: 0));
    private static readonly Lazy<string> LateStartBframesMpegTs = new(() => LateStartTs("late-start-bframes.ts", bframes: 3));

    // Uneven GOPs, as scene cuts make them: H.264 with keyframes only where forced (0, 18, 22 and 32.4 s, so raw about 1.4,
    // 19.4, 23.4 and 33.8 s) + AAC, 45 s, in MPEG-TS.
    private static string UnevenGopTs(string fileName, int bframes) => Generate(fileName, _ =>
        "-f lavfi -i testsrc2=size=320x240:rate=24:duration=45 " +
        "-f lavfi -i sine=frequency=440:sample_rate=48000:duration=45 " +
        "-filter_complex \"[1:a]aformat=sample_fmts=fltp:channel_layouts=stereo[a0]\" " +
        "-map 0:v -map \"[a0]\" " +
        $"-c:v libx264 -preset ultrafast -pix_fmt yuv420p -bf {bframes} -x264-params keyint=infinite:scenecut=0 " +
        "-force_key_frames 0,18,22,32.4 -c:a aac -b:a 128k -t 45");

    private static readonly Lazy<string> UnevenGopMpegTs = new(() => UnevenGopTs("uneven-gop.ts", bframes: 0));
    private static readonly Lazy<string> UnevenGopBframesMpegTs = new(() => UnevenGopTs("uneven-gop-bframes.ts", bframes: 3));

    // One keyframe, at the start (x264's keyint=infinite), 72 s of tiny video in MPEG-TS.
    private static readonly Lazy<string> SingleKeyframeMpegTs = new(() => Generate("single-keyframe.ts", _ =>
        "-f lavfi -i testsrc2=size=160x120:rate=24:duration=72 -map 0:v " +
        "-c:v libx264 -preset ultrafast -pix_fmt yuv420p -bf 0 -x264-params keyint=infinite:scenecut=0 -t 72"));

    private static readonly Lazy<string> AacOnlyMpegTs = new(() => Generate("aac-only.ts", _ =>
        "-f lavfi -i sine=frequency=440:sample_rate=48000:duration=20 " +
        "-filter_complex \"[0:a]aformat=sample_fmts=fltp:channel_layouts=stereo[a0]\" " +
        "-map \"[a0]\" -c:a aac -b:a 128k -t 20"));

    private static readonly Lazy<string> HevcEac3Long = new(() => Generate("hevc-eac3-60s.mkv", _ =>
        "-f lavfi -i testsrc2=size=320x240:rate=24:duration=60 " +
        "-f lavfi -i sine=frequency=440:sample_rate=48000:duration=60 " +
        "-filter_complex \"[1:a]aformat=sample_fmts=fltp:channel_layouts=stereo[a0]\" " +
        "-map 0:v -map \"[a0]\" " +
        $"{HevcEncoder} -c:a eac3 -b:a 192k -disposition:a:0 default -t 60"));

    // faststart: the index (moov) is written before the media, so it is read at open and a seek reads only media.
    private static readonly Lazy<string> H264AacLong = new(() => Generate("h264-aac-60s.mp4", _ =>
        "-f lavfi -i testsrc2=size=320x240:rate=24:duration=60 " +
        "-f lavfi -i sine=frequency=440:sample_rate=48000:duration=60 " +
        "-filter_complex \"[1:a]aformat=sample_fmts=fltp:channel_layouts=stereo[a0]\" " +
        "-map 0:v -map \"[a0]\" " +
        $"-c:v libx264 -preset ultrafast -pix_fmt yuv420p -bf 0 {GopEvery2s} -sc_threshold 0 " +
        "-c:a aac -b:a 128k -movflags +faststart -t 60"));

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

    // M3 track/subtitle fixtures. Audio 0 rus AC-3 2ch (default), 1 rus AC-3 5.1, 2 eng E-AC-3 5.1, 3 eng AAC 2ch commentary;
    // subtitles 0 eng SRT, 1 eng SRT "English SDH", 2 eng ASS (forced), 3 rus SRT. Stream indices: video 0, audio 1-4, subs 5-8.
    private static readonly Lazy<string> MultiLanguage = new(() => Generate("multi-language.mkv", _ =>
        $"{Video} {Sine440} -i \"{SubFile("eng.srt")}\" -i \"{SubFile("eng-sdh.srt")}\" " +
        $"-i \"{SubFile("eng-forced.ass")}\" -i \"{SubFile("rus.srt")}\" " +
        "-filter_complex \"[1:a]asplit=4[b0][b1][b2][b3];" +
        "[b0]aformat=sample_fmts=fltp:channel_layouts=stereo[a0];" +
        "[b1]aformat=sample_fmts=fltp:channel_layouts=5.1(side)[a1];" +
        "[b2]aformat=sample_fmts=fltp:channel_layouts=5.1(side)[a2];" +
        "[b3]aformat=sample_fmts=fltp:channel_layouts=stereo[a3]\" " +
        "-map 0:v -map \"[a0]\" -map \"[a1]\" -map \"[a2]\" -map \"[a3]\" -map 2:s -map 3:s -map 4:s -map 5:s " +
        $"{HevcEncoder} " +
        "-c:a:0 ac3 -b:a:0 192k -c:a:1 ac3 -b:a:1 384k -c:a:2 eac3 -b:a:2 384k -c:a:3 aac -b:a:3 128k " +
        "-c:s:0 srt -c:s:1 srt -c:s:2 ass -c:s:3 srt " +
        "-metadata:s:a:0 language=rus -metadata:s:a:1 language=rus -metadata:s:a:2 language=eng -metadata:s:a:3 language=eng " +
        "-metadata:s:a:3 \"title=Director's Commentary\" " +
        "-metadata:s:s:0 language=eng -metadata:s:s:1 language=eng -metadata:s:s:1 \"title=English SDH\" " +
        "-metadata:s:s:2 language=eng -metadata:s:s:3 language=rus " +
        "-disposition:v:0 default -disposition:a:0 default -disposition:a:1 0 -disposition:a:2 0 -disposition:a:3 0 " +
        "-disposition:s:0 0 -disposition:s:1 0 -disposition:s:2 forced -disposition:s:3 0 " +
        "-t 8"));

    private static readonly Lazy<string> H264MovText = new(() => Generate("h264-movtext.mp4", _ =>
        $"{Video} {Sine440} -i \"{SubFile("eng.srt")}\" " +
        "-filter_complex \"[1:a]aformat=sample_fmts=fltp:channel_layouts=stereo[a0]\" " +
        "-map 0:v -map \"[a0]\" -map 2:s " +
        $"-c:v libx264 -preset ultrafast -pix_fmt yuv420p -bf 0 {GopEvery2s} -sc_threshold 0 " +
        "-c:a aac -b:a 128k -c:s mov_text -metadata:s:s:0 language=eng -t 6"));

    // M9 chapter fixtures: 16 s, 24 fps SDR, a 2 s GOP, a 16 s sine (the shared Sine440 is 8 s) and an embedded English SRT
    // ("Line one" 1-2 s, "Line two" 5-7 s). The chapters come from an ffmetadata file written next to the clips.
    private const string ChapterInputs =
        "-f lavfi -i testsrc2=size=320x240:rate=24:duration=16 -f lavfi -i sine=frequency=440:sample_rate=48000:duration=16";

    private static string ChapterClip(string fileName, string metaFile, string subtitleCodec, string extra = "", int limitSeconds = 16) => Generate(fileName, _ =>
        $"{ChapterInputs} -i \"{SubFile("chapter-subs.srt")}\" -i \"{SubFile(metaFile)}\" " +
        "-filter_complex \"[1:a]aformat=sample_fmts=fltp:channel_layouts=stereo[a0]\" " +
        "-map 0:v -map \"[a0]\" -map 2:s -map_metadata 3 -map_chapters 3 " +
        $"-c:v libx264 -preset ultrafast -pix_fmt yuv420p -bf 0 {GopEvery2s} -sc_threshold 0 " +
        $"-c:a aac -b:a 128k -c:s {subtitleCodec} -metadata:s:s:0 language=eng {extra} -t {limitSeconds}");

    private static readonly Lazy<string> ChaptersMkvClip = new(() => ChapterClip("chapters-sync.mkv", "chapters-4.txt", "srt"));
    private static readonly Lazy<string> ChaptersMp4Clip = new(() => ChapterClip("chapters-sync.mp4", "chapters-4.txt", "mov_text"));
    private static readonly Lazy<string> ManyChaptersMkvClip = new(() => ChapterClip("chapters-40.mkv", "chapters-40.txt", "srt"));
    private static readonly Lazy<string> ChaptersOffsetMkvClip = new(() =>
        // -t counts after the offset: the muxer would drop the chapters that start past it.
        ChapterClip("chapters-offset.mkv", "chapters-4-offset.txt", "srt", "-output_ts_offset 10", limitSeconds: 26));

    private const string FlashBeepVideo =
        "-f lavfi -i color=black:s=1280x720:r=24:d=60 -f lavfi -i \"aevalsrc='if(lt(mod(t,2),0.1),sin(2*PI*1000*t),0)':s=48000:d=60\" " +
        "-vf \"drawbox=t=fill:c=white:enable='lt(mod(t,2),1/24)'\" " +
        $"-c:v libx264 -preset ultrafast -pix_fmt yuv420p -bf 0 {GopEvery2s} -sc_threshold 0 -t 60 ";

    private static readonly Lazy<string> FlashBeepAac = new(() => Generate("flash-beep-aac.mp4", _ =>
        FlashBeepVideo + "-c:a aac -b:a 128k"));
    private static readonly Lazy<string> FlashBeepEac3 = new(() => Generate("flash-beep-eac3.mkv", _ =>
        FlashBeepVideo + "-c:a eac3 -b:a 192k"));

    // ffmpeg cannot encode an image subtitle from text, so the fixture writes a tiny PGS .sup itself and copies it into MKV.
    private static readonly Lazy<string> PgsOnly = new(() => Generate("pgs-only.mkv", _ =>
        // -copyts keeps the .sup's own PTS (1 s and 2 s); without it ffmpeg shifts the input to start at 0.
        $"-copyts {Video} {Sine440} -copyts -i \"{SubFile("image.sup")}\" " +
        "-filter_complex \"[1:a]aformat=sample_fmts=fltp:channel_layouts=stereo[a0]\" " +
        "-map 0:v -map \"[a0]\" -map 2:s " +
        $"{HevcEncoder} -c:a aac -b:a 128k -c:s copy -metadata:s:s:0 language=eng -t 4"));

    // M8 picture subtitles: two PGS tracks on a 1920x1080 canvas (PgsSup.TrackA and TrackB) over a 320x180 video.
    // French audio, so the subtitle rule picks track A (stream 2) with no key press. -copyts as PgsOnly: the .sup times stay.
    private static readonly Lazy<string> PicturePgs = new(() =>
    {
        var trackA = SubFile("picture-a.sup");
        var trackB = SubFile("picture-b.sup");
        File.WriteAllBytes(trackA, PgsSup.TrackA());
        File.WriteAllBytes(trackB, PgsSup.TrackB());
        return Generate("picture-pgs.mkv", _ =>
            $"-copyts -f lavfi -i testsrc2=size=320x180:rate=24:duration=8 {Sine440} " +
            $"-copyts -i \"{trackA}\" -copyts -i \"{trackB}\" " +
            "-map 0:v -map 1:a -map 2:s -map 3:s " +
            $"{HevcEncoder} -c:a aac -b:a 128k -c:s copy " +
            "-metadata:s:a:0 language=fre -metadata:s:s:0 language=eng -metadata:s:s:1 language=eng " +
            "-metadata:s:s:1 \"title=English SDH\" -disposition:s:0 0 -disposition:s:1 0 -t 8");
    });

    // The same file with its PGS tracks re-encoded as VobSub: -fix_sub_duration ends each event at the next one (and drops
    // the clears), -canvas_size gives the encoder its size.
    private static readonly Lazy<string> PictureVobSub = new(() => Generate("picture-vobsub.mkv", _ =>
        $"-fix_sub_duration -canvas_size 1920x1080 -i \"{PicturePgs.Value}\" -map 0 -c:v copy -c:a copy -c:s dvdsub"));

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

    /// <summary>The <see cref="Eac3OnlyMkv"/> recipe with the container title "Northbound S01E03 The Pass".</summary>
    public static string TitledMkv() => Titled.Value;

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

    /// <summary>
    /// H.264 320x240 24 fps with a keyframe every 10 s + AAC (ADTS) stereo + DVB subtitles (an event every 4 s from the
    /// start, each cleared after 1 s), 60 s, in MPEG-TS starting at about 1.4 s: for seeking between distant keyframes.
    /// </summary>
    public static string H264LongGopTs() => H264LongGopMpegTs.Value;

    /// <summary><see cref="H264LongGopTs"/> with 3 B-frames per mini-GOP (closed GOPs, packets in decode order).</summary>
    public static string H264LongGopBframesTs() => H264LongGopBframesMpegTs.Value;

    /// <summary>
    /// H.264 320x240 24 fps with a keyframe every 10 s + AAC stereo, 20 s, in MPEG-TS written with a 600 s offset: the media
    /// starts at about 601.4 s, its first keyframe just after.
    /// </summary>
    public static string LateStartTs() => LateStartMpegTs.Value;

    /// <summary><see cref="LateStartTs"/> with 3 B-frames per mini-GOP.</summary>
    public static string LateStartBframesTs() => LateStartBframesMpegTs.Value;

    /// <summary>
    /// H.264 320x240 24 fps with keyframes only at 0, 18, 22 and 32.4 s of the source (raw about 1.4, 19.4, 23.4 and 33.8 s)
    /// + AAC stereo, 45 s, in MPEG-TS: GOPs of 18, 4, 10.4 and 12.6 s.
    /// </summary>
    public static string UnevenGopTs() => UnevenGopMpegTs.Value;

    /// <summary><see cref="UnevenGopTs"/> with 3 B-frames per mini-GOP.</summary>
    public static string UnevenGopBframesTs() => UnevenGopBframesMpegTs.Value;

    /// <summary>H.264 160x120 24 fps with a single keyframe (the first frame), 72 s, in MPEG-TS starting at about 1.4 s.</summary>
    public static string SingleKeyframeTs() => SingleKeyframeMpegTs.Value;

    /// <summary>AAC (ADTS) stereo only, 20 s, in MPEG-TS.</summary>
    public static string AacOnlyTs() => AacOnlyMpegTs.Value;

    /// <summary>HEVC 320x240 24 fps (a keyframe every 2 s) + E-AC-3 stereo, both 60 s, in MKV: for seeking.</summary>
    public static string HevcEac3LongMkv() => HevcEac3Long.Value;

    /// <summary>
    /// H.264 320x240 24 fps (a keyframe every 2 s) + AAC stereo, both 60 s, in MP4 with the index up front (faststart): for
    /// seeking with a held byte range, since a seek reads nothing but media.
    /// </summary>
    public static string H264AacLongMp4() => H264AacLong.Value;

    /// <summary>HEVC 320x240 24 fps for 45 s + E-AC-3 stereo that ends at 15 s, in MKV.</summary>
    public static string ShortAudioMkv() => ShortAudio.Value;

    /// <summary>
    /// HEVC 320x240 24 fps + E-AC-3 stereo, both 30 s, in MKV with the audio muxed about 12 s behind its video in
    /// file order (audio for time T sits next to video for T + 12 s), so the audio's tail comes after the video ends.
    /// </summary>
    public static string LaggingAudioMkv() => LaggingAudio.Value;

    /// <summary>
    /// HEVC + 4 audio (rus AC-3 2ch default, rus AC-3 6ch, eng E-AC-3 6ch, eng AAC 2ch "Director's Commentary") + 4 subtitles
    /// (eng SRT, eng SRT "English SDH", eng ASS forced, rus SRT), 8 s. Stream indices: video 0, audio 1-4, subtitles 5-8.
    /// </summary>
    public static string MultiLanguageMkv() => MultiLanguage.Value;

    /// <summary>H.264 + AAC stereo + one eng <c>mov_text</c> track with the same 3 cues as track 0 of <see cref="MultiLanguageCues"/>, 6 s.
    /// mov_text has empty gap samples between cues (6 packets, 0-5 s).</summary>
    public static string H264MovTextMp4() => H264MovText.Value;

    /// <summary>HEVC + AAC + one image subtitle track (PGS, <c>hdmv_pgs_subtitle</c>; one cue at 1-2 s), 4 s.</summary>
    public static string PgsOnlyMkv() => PgsOnly.Value;

    /// <summary>
    /// HEVC 320x180 + AAC fre + two eng PGS tracks on a 1920x1080 canvas, 8 s. Stream indices: video 0, audio 1, subtitles 2
    /// (A: <see cref="PgsSup.Bottom"/> at 1 s, with <see cref="PgsSup.Top"/> at 3 s, cleared at 5 s) and 3 ("English SDH":
    /// <see cref="PgsSup.Sdh"/> at 2 s, cleared at 4 s).
    /// </summary>
    public static string PicturePgsMkv() => PicturePgs.Value;

    /// <summary>
    /// <see cref="PicturePgsMkv"/> with both subtitle tracks as VobSub (<c>dvd_subtitle</c>, canvas 1920x1080): events with
    /// durations (track A 1-3 s and 3-5 s, track B 2-4 s) and no clears. Same stream indices.
    /// </summary>
    public static string PictureVobSubMkv() => PictureVobSub.Value;

    /// <summary>
    /// Expected cues for subtitle track <paramref name="subtitleOrdinal"/> (0-3) of <see cref="MultiLanguageMkv"/>, at 1-2 s, 3-4 s
    /// and 5-6 s. The ASS track's text is in plain form: <c>{...}</c> blocks removed, <c>\N</c> turned into a line break.
    /// </summary>
    public static IReadOnlyList<(TimeSpan Start, TimeSpan End, string Text)> MultiLanguageCues(int subtitleOrdinal)
    {
        var words = new[] { "one", "two", "three" };
        var texts = subtitleOrdinal switch
        {
            0 => words.Select(w => $"English {w}"),
            1 => words.Select(w => $"SDH {w}"),
            2 => words.Select(w => $"Forced {w}\nsecond line"),
            3 => words.Select(w => $"Russian {w}"),
            _ => throw new ArgumentOutOfRangeException(nameof(subtitleOrdinal)),
        };
        return texts.Select((t, i) => (TimeSpan.FromSeconds(1 + 2 * i), TimeSpan.FromSeconds(2 + 2 * i), t)).ToList();
    }

    /// <summary>
    /// M9: 16 s, 24 fps SDR, a 2 s GOP, AAC stereo and one embedded English SRT ("Line one" 1-2 s, "Line two" 5-7 s), with four
    /// chapters: <c>Opening</c> 0-4 s, an untitled 4-8 s, <c>The Harbour</c> 8-12 s and <c>Night Crossing</c> 12-16 s.
    /// </summary>
    public static string ChaptersMkv() => ChaptersMkvClip.Value;

    /// <summary><see cref="ChaptersMkv"/> as MP4 (<c>mov_text</c> subtitles): the chapters are FFmpeg's QuickTime chapter track.</summary>
    public static string ChaptersMp4() => ChaptersMp4Clip.Value;

    /// <summary><see cref="ChaptersMkv"/>'s video with 40 chapters of 400 ms, <c>Part 1</c> to <c>Part 40</c>.</summary>
    public static string ManyChaptersMkv() => ManyChaptersMkvClip.Value;

    /// <summary><see cref="ChaptersMkv"/> with every timestamp 10 s later (<c>-output_ts_offset 10</c>): the time domain check.</summary>
    public static string ChaptersOffsetMkv() => ChaptersOffsetMkvClip.Value;

    /// <summary>60 s, 1280x720: a white frame and a 1 kHz beep every 2 s, AAC audio (the PCM route). For the owner's sync check.</summary>
    public static string FlashBeepAacMp4() => FlashBeepAac.Value;

    /// <summary><see cref="FlashBeepAacMp4"/> with E-AC-3 audio (the compressed route where Dolby's decoder is present).</summary>
    public static string FlashBeepEac3Mkv() => FlashBeepEac3.Value;

    private static string SubFile(string name) => Path.Combine(Folder.Value, name);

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
        WriteM3Subtitles(folder);
        WriteChapterFiles(folder);
        return folder;
    }

    private static string ChapterMeta(IEnumerable<(long Start, long End, string? Title)> chapters, long offsetMs = 0) =>
        ";FFMETADATA1\n" + string.Concat(chapters.Select(c =>
            $"[CHAPTER]\nTIMEBASE=1/1000\nSTART={c.Start + offsetMs}\nEND={c.End + offsetMs}\n" + (c.Title is null ? "" : $"title={c.Title}\n")));

    private static void WriteChapterFiles(string folder)
    {
        (long, long, string?)[] four = [(0, 4000, "Opening"), (4000, 8000, null), (8000, 12000, "The Harbour"), (12000, 16000, "Night Crossing")];
        File.WriteAllText(Path.Combine(folder, "chapters-4.txt"), ChapterMeta(four));
        File.WriteAllText(Path.Combine(folder, "chapters-4-offset.txt"), ChapterMeta(four, OffsetChapterShiftMs));
        File.WriteAllText(Path.Combine(folder, "chapters-40.txt"),
            ChapterMeta(Enumerable.Range(0, 40).Select(i => ((long)i * 400, (long)(i + 1) * 400, (string?)$"Part {i + 1}"))));
        File.WriteAllText(Path.Combine(folder, "chapter-subs.srt"),
            "1\r\n00:00:01,000 --> 00:00:02,000\r\nLine one\r\n\r\n2\r\n00:00:05,000 --> 00:00:07,000\r\nLine two\r\n");
    }

    /// <summary>
    /// How far the chapters of <see cref="ChaptersOffsetMkv"/> are written past 0. <c>-output_ts_offset</c> moves the packets
    /// and not the chapters (checked with ffprobe), so the ffmetadata carries the shift itself.
    /// </summary>
    private const long OffsetChapterShiftMs = 10_000;

    private static string Srt(string prefix) =>
        string.Concat(new[] { "one", "two", "three" }.Select((w, i) =>
            $"{i + 1}\r\n00:00:0{1 + 2 * i},000 --> 00:00:0{2 + 2 * i},000\r\n{prefix} {w}\r\n\r\n"));

    private static void WriteM3Subtitles(string folder)
    {
        File.WriteAllText(Path.Combine(folder, "eng.srt"), Srt("English"));
        File.WriteAllText(Path.Combine(folder, "eng-sdh.srt"), Srt("SDH"));
        File.WriteAllText(Path.Combine(folder, "rus.srt"), Srt("Russian"));

        var ass = new System.Text.StringBuilder(
            "[Script Info]\nScriptType: v4.00+\nPlayResX: 320\nPlayResY: 240\n\n" +
            "[V4+ Styles]\nFormat: Name, Fontname, Fontsize, PrimaryColour, SecondaryColour, OutlineColour, BackColour, Bold, Italic, " +
            "Underline, StrikeOut, ScaleX, ScaleY, Spacing, Angle, BorderStyle, Outline, Shadow, Alignment, MarginL, MarginR, MarginV, Encoding\n" +
            "Style: Default,Arial,20,&H00FFFFFF,&H000000FF,&H00000000,&H00000000,0,0,0,0,100,100,0,0,1,1,0,2,10,10,10,1\n\n" +
            "[Events]\nFormat: Layer, Start, End, Style, Name, MarginL, MarginR, MarginV, Effect, Text\n");
        var words = new[] { "one", "two", "three" };
        for (var i = 0; i < 3; i++)
            ass.Append($"Dialogue: 0,0:00:0{1 + 2 * i}.00,0:00:0{2 + 2 * i}.00,Default,,0,0,0,,Forced {{\\i1}}{words[i]}{{\\i0}}\\Nsecond line\n");
        File.WriteAllText(Path.Combine(folder, "eng-forced.ass"), ass.ToString());

        File.WriteAllBytes(Path.Combine(folder, "image.sup"), BuildPgsSup());
    }

    /// <summary>A raw PGS (.sup) stream: one 8x2 white box shown at 1 s and cleared at 2 s.</summary>
    private static byte[] BuildPgsSup()
    {
        var output = new List<byte>();
        void U16(List<byte> b, int v) { b.Add((byte)(v >> 8)); b.Add((byte)v); }
        void Segment(int pts90k, byte type, List<byte> payload)
        {
            output.Add((byte)'P'); output.Add((byte)'G');
            U16(output, pts90k >> 16); U16(output, pts90k & 0xFFFF);
            U16(output, 0); U16(output, 0); // DTS
            output.Add(type);
            U16(output, payload.Count);
            output.AddRange(payload);
        }
        List<byte> Pcs(bool show)
        {
            var p = new List<byte>();
            U16(p, 320); U16(p, 240); p.Add(0x10); U16(p, show ? 1 : 2);
            p.Add(show ? (byte)0x80 : (byte)0x00); p.Add(0); p.Add(0); p.Add(show ? (byte)1 : (byte)0);
            if (show) { U16(p, 0); p.Add(0); p.Add(0); U16(p, 100); U16(p, 200); }
            return p;
        }
        List<byte> Wds()
        {
            var p = new List<byte> { 1, 0 };
            U16(p, 100); U16(p, 200); U16(p, 8); U16(p, 2);
            return p;
        }

        const int show90k = 90000, hide90k = 180000;
        Segment(show90k, 0x16, Pcs(true));
        Segment(show90k, 0x17, Wds());
        Segment(show90k, 0x14, [0, 0, 1, 235, 128, 128, 255]);
        var ods = new List<byte>();
        U16(ods, 0); ods.Add(0); ods.Add(0xC0);
        byte[] rle = [0x00, 0x88, 0x01, 0x00, 0x00, 0x00, 0x88, 0x01, 0x00, 0x00]; // two rows of 8 px, colour 1
        var len = rle.Length + 4;
        ods.Add((byte)(len >> 16)); U16(ods, len & 0xFFFF);
        U16(ods, 8); U16(ods, 2);
        ods.AddRange(rle);
        Segment(show90k, 0x15, ods);
        Segment(show90k, 0x80, []);
        Segment(hide90k, 0x16, Pcs(false));
        Segment(hide90k, 0x17, Wds());
        Segment(hide90k, 0x80, []);
        return [.. output];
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
