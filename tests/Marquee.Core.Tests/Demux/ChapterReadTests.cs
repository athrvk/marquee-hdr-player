using System.Collections.Concurrent;
using Marquee.Core.Demux;
using Marquee.Core.IO;
using Marquee.Core.Playback;
using Marquee.Core.Tests.Fixtures;
using Marquee.Core.Tests.Playback;

namespace Marquee.Core.Tests.Demux;

public class ChapterReadTests
{
    private static TimeSpan S(double seconds) => TimeSpan.FromSeconds(seconds);

    [FfmpegFact]
    public void Matroska_chapters_are_read_with_titles()
    {
        using var source = new FileByteSource(SyntheticClips.ChaptersMkv());
        using var demuxer = MediaDemuxer.Open(source);

        Assert.Equal([S(0), S(4), S(8), S(12)], demuxer.Chapters.Select(c => c.Start));
        Assert.Equal([S(4), S(8), S(12), S(16)], demuxer.Chapters.Select(c => c.End));
        Assert.Equal(["Opening", null, "The Harbour", "Night Crossing"], demuxer.Chapters.Select(c => c.Title));
    }

    [FfmpegFact]
    public void A_file_without_chapters_reads_none()
    {
        using var source = new FileByteSource(SyntheticClips.H264AacMp4());
        using var demuxer = MediaDemuxer.Open(source);

        Assert.Empty(demuxer.Chapters);
    }

    [FfmpegFact]
    public async Task Mp4_chapters_are_read_and_no_chapter_track_is_a_subtitle_track()
    {
        // FFmpeg exposes the MP4 chapter track as one more stream (a data stream with codec bin_data, tag "text") that it sets to
        // discard-all at open. That flag is the marker: the stream is read for chapters and never listed.
        using (var source = new FileByteSource(SyntheticClips.ChaptersMp4()))
        using (var demuxer = MediaDemuxer.Open(source))
        {
            Assert.Equal(4, demuxer.Streams.Count);
            Assert.Equal([false, false, false, true], demuxer.Streams.Select(s => s.DiscardedAtOpen));
            Assert.Equal("mov_text", demuxer.Streams[2].CodecName);
            Assert.NotEmpty(demuxer.Chapters);
        }

        var env = await PlaybackEnvironment.DetectAsync();
        using var marquee = GuardedOpen.Open(new FileByteSource(SyntheticClips.ChaptersMp4()), env);

        var subtitle = Assert.Single(marquee.Tracks.Subtitles);
        Assert.Equal("mov_text", marquee.SubtitleCodec(subtitle.StreamIndex));
        Assert.Equal("Opening", marquee.Chapters.Items[0].Title);
        Assert.Contains(marquee.Chapters.Items, c => c.Title == "The Harbour" && c.Start == S(8));
        Assert.Equal(marquee.Chapters.Items.Select(c => c.Start).Distinct(), marquee.Chapters.Items.Select(c => c.Start)); // no repeats
    }

    [FfmpegFact]
    public async Task Chapters_and_packets_share_the_time_domain()
    {
        var env = await PlaybackEnvironment.DetectAsync();
        using var source = GuardedOpen.Open(new FileByteSource(SyntheticClips.ChaptersOffsetMkv()), env);

        Assert.InRange(source.StartPosition.TotalSeconds, 9.95, 10.05);
        Assert.Equal(4, source.Chapters.Count);
        Assert.All(source.Chapters.Items.Zip(new[] { 0.0, 4, 8, 12 }),
            p => Assert.InRange(p.First.Start.TotalSeconds, p.Second - 0.001, p.Second + 0.001));
    }

    [FfmpegFact]
    public async Task The_source_gives_the_clean_list_with_untitled_chapters_named()
    {
        var env = await PlaybackEnvironment.DetectAsync();
        using var source = GuardedOpen.Open(new FileByteSource(SyntheticClips.ChaptersMkv()), env);

        Assert.Equal(["Opening", "Chapter 2", "The Harbour", "Night Crossing"], source.Chapters.Items.Select(c => c.Title));
        Assert.Equal([1, 2, 3, 4], source.Chapters.Items.Select(c => c.Number));
        Assert.InRange(source.FrameDuration.TotalSeconds, 1.0 / 24 - 0.001, 1.0 / 24 + 0.001);
    }

    [FfmpegFact]
    public async Task Forty_chapters_are_read()
    {
        var env = await PlaybackEnvironment.DetectAsync();
        using var source = GuardedOpen.Open(new FileByteSource(SyntheticClips.ManyChaptersMkv()), env);

        Assert.Equal(40, source.Chapters.Count);
        Assert.Equal("Part 1", source.Chapters.Items[0].Title);
        Assert.Equal("Part 40", source.Chapters.Items[39].Title);
        Assert.InRange(source.Chapters.Items[39].Start.TotalSeconds, 0.4 * 39 - 0.001, 0.4 * 39 + 0.001);
    }

    [FfmpegFact]
    public async Task The_open_note_names_the_count_and_first_chapter()
    {
        var env = await PlaybackEnvironment.DetectAsync();

        using (var source = GuardedOpen.Open(new FileByteSource(SyntheticClips.ChaptersMkv()), env))
        {
            var logs = new ConcurrentQueue<string>();
            source.Log += logs.Enqueue; // the open notes replay to a subscriber
            Assert.Contains("chapters: 4 (first \"Opening\" at 0:00:00.000)", logs);
        }

        using (var source = GuardedOpen.Open(new FileByteSource(SyntheticClips.H264AacMp4()), env))
        {
            var logs = new ConcurrentQueue<string>();
            source.Log += logs.Enqueue;
            Assert.Contains("chapters: none", logs);
            Assert.Equal(0, source.Chapters.Count);
        }
    }

    [FfmpegFact]
    public void The_flash_beep_clips_have_their_streams()
    {
        foreach (var (path, codec) in new[] { (SyntheticClips.FlashBeepAacMp4(), "aac"), (SyntheticClips.FlashBeepEac3Mkv(), "eac3") })
        {
            using var source = new FileByteSource(path);
            using var demuxer = MediaDemuxer.Open(source);

            Assert.Contains(demuxer.Streams, s => s.Kind == StreamKind.Video && s.Width == 1280 && s.Height == 720);
            Assert.Contains(demuxer.Streams, s => s.Kind == StreamKind.Audio && s.CodecName == codec);
            Assert.InRange(demuxer.Duration.TotalSeconds, 59.5, 60.5);
        }
    }
}
