using System.Text;
using Marquee.Core.Demux;
using Marquee.Core.IO;
using Marquee.Core.Subtitles;
using Marquee.Core.Tests.Fixtures;

namespace Marquee.Core.Tests.Subtitles;

public class SidecarReaderTests
{
    private const int Index = 1000;

    private const string Srt =
        "1\r\n00:00:01,000 --> 00:00:03,000\r\nHello\r\n\r\n" +
        "2\r\n00:00:03,000 --> 00:00:04,500\r\nTwo lines\r\nhere\r\n";

    private const string Ass =
        "[Script Info]\nScriptType: v4.00+\nPlayResX: 384\nPlayResY: 288\n\n" +
        "[V4+ Styles]\n" +
        "Format: Name, Fontname, Fontsize, PrimaryColour, SecondaryColour, OutlineColour, BackColour, Bold, Italic, Underline, " +
        "StrikeOut, ScaleX, ScaleY, Spacing, Angle, BorderStyle, Outline, Shadow, Alignment, MarginL, MarginR, MarginV, Encoding\n" +
        "Style: Default,Arial,20,&H00FFFFFF,&H000000FF,&H00000000,&H00000000,0,0,0,0,100,100,0,0,1,1,0,2,10,10,10,1\n\n" +
        "[Events]\n" +
        "Format: Layer, Start, End, Style, Name, MarginL, MarginR, MarginV, Effect, Text\n" +
        "Dialogue: 0,0:00:01.00,0:00:03.00,Default,,0,0,0,,{\\i1}Hello{\\i0}\\Nthere\n" +
        "Dialogue: 0,0:00:04.00,0:00:05.00,Default,,0,0,0,,Second\n";

    private const string WebVtt =
        "WEBVTT\n\n" +
        "00:00:01.000 --> 00:00:03.000\nHello\n\n" +
        "00:00:03.000 --> 00:00:04.500\nTwo lines\nhere\n";

    private static readonly SubtitleCue[] SrtCues =
    [
        new(Index, TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(2), "Hello"),
        new(Index, TimeSpan.FromSeconds(3), TimeSpan.FromSeconds(1.5), "Two lines\nhere"),
    ];

    private static byte[] Utf8(string s) => Encoding.UTF8.GetBytes(s);

    private static (IReadOnlyList<SubtitleCue> Cues, List<string> Log) Read(byte[] content)
    {
        var log = new List<string>();
        return (SidecarReader.Read(content, Index, log.Add), log);
    }

    [Fact]
    public void An_srt_gives_its_cues_in_order()
    {
        var (cues, log) = Read(Utf8(Srt));
        Assert.Equal(SrtCues, cues);
        Assert.Empty(log);
    }

    [Fact]
    public void An_srt_out_of_order_comes_back_in_time_order()
    {
        const string swapped =
            "1\r\n00:00:03,000 --> 00:00:04,500\r\nTwo lines\r\nhere\r\n\r\n" +
            "2\r\n00:00:01,000 --> 00:00:03,000\r\nHello\r\n";
        Assert.Equal(SrtCues, Read(Utf8(swapped)).Cues);
    }

    [Fact]
    public void An_ass_gives_plain_text()
    {
        var (cues, log) = Read(Utf8(Ass));
        Assert.Equal(
        [
            new SubtitleCue(Index, TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(2), "Hello\nthere"),
            new SubtitleCue(Index, TimeSpan.FromSeconds(4), TimeSpan.FromSeconds(1), "Second"),
        ], cues);
        Assert.Empty(log);
    }

    [Fact]
    public void A_webvtt_file_gives_its_cues()
    {
        var (cues, log) = Read(Utf8(WebVtt));
        Assert.Equal(SrtCues, cues);
        Assert.Empty(log);
    }

    [Fact]
    public void A_UTF8_BOM_file_reads_the_same()
    {
        Assert.Equal(SrtCues, Read([.. Encoding.UTF8.GetPreamble(), .. Utf8(Srt)]).Cues);
        Assert.Equal(SrtCues, Read([.. Encoding.UTF8.GetPreamble(), .. Utf8(WebVtt)]).Cues);
    }

    [Fact]
    public void A_UTF16_file_reads_the_same()
    {
        Assert.Equal(SrtCues, Read([.. Encoding.Unicode.GetPreamble(), .. Encoding.Unicode.GetBytes(Srt)]).Cues);
        Assert.Equal(SrtCues, Read([.. Encoding.BigEndianUnicode.GetPreamble(), .. Encoding.BigEndianUnicode.GetBytes(Srt)]).Cues);
    }

    [Fact]
    public void A_Windows_1252_file_keeps_its_accents()
    {
        // "Café déjà vu" in Windows-1252: é = E9, à = E0 (not valid UTF-8).
        byte[] text = [0x43, 0x61, 0x66, 0xE9, 0x20, 0x64, 0xE9, 0x6A, 0xE0, 0x20, 0x76, 0x75];
        byte[] content = [.. Utf8("1\r\n00:00:01,000 --> 00:00:03,000\r\n"), .. text, .. Utf8("\r\n")];

        // Pinned to Windows-1252 through the seam, so the test doesn't depend on the machine's ANSI code page.
        var cue = Assert.Single(SidecarReader.Read(content, Index, SubtitleEncoding.Windows1252, null));
        Assert.Equal("Café déjà vu", cue.Text);
    }

    [Fact]
    public void A_broken_file_gives_no_cues_and_no_exception()
    {
        var (cues, log) = Read(Utf8("<html><body>Not found</body></html>"));
        Assert.Empty(cues);
        Assert.Single(log);
    }

    [Fact]
    public void An_empty_file_gives_no_cues()
    {
        var (cues, log) = Read([]);
        Assert.Empty(cues);
        Assert.Single(log);
    }

    [FfmpegFact]
    public void The_sidecar_demuxer_refuses_video_containers()
    {
        // MultiLanguageMkv has text subtitle tracks. Through the reader, a container's bytes are not valid UTF-8 and get
        // re-encoded (and so mangled) before the demuxer sees them, so the whitelist is also checked on the raw bytes.
        foreach (var clip in new[] { SyntheticClips.HevcEac3Mkv(), SyntheticClips.MultiLanguageMkv() })
        {
            var bytes = File.ReadAllBytes(clip);
            var (cues, log) = Read(bytes);
            Assert.Empty(cues);
            Assert.StartsWith("Subtitle file not read (could not open)", Assert.Single(log));

            using (var playable = MediaDemuxer.Open(new MemoryByteSource(bytes))) Assert.NotEmpty(playable.Streams);
            Assert.Throws<InvalidDataException>(() => MediaDemuxer.Open(new MemoryByteSource(bytes), SidecarReader.FormatWhitelist));
        }
    }

    [Fact]
    public void A_subtitle_format_outside_the_whitelist_gives_no_cues()
    {
        // SAMI: plain text FFmpeg can read, but not one of the sidecar formats.
        var content = Utf8("<SAMI><BODY><SYNC Start=1000><P>Hello</P></SYNC><SYNC Start=3000><P>Again</P></SYNC></BODY></SAMI>\r\n");
        using (var readable = MediaDemuxer.Open(new MemoryByteSource(content), "sami"))
            Assert.Contains(readable.Streams, s => s.Kind == StreamKind.Subtitle);

        var (cues, log) = Read(content);
        Assert.Empty(cues);
        Assert.StartsWith("Subtitle file not read (could not open)", Assert.Single(log));
    }

    [Fact]
    public void A_sidecar_file_is_read_from_its_path()
    {
        var path = Path.Combine(Path.GetTempPath(), $"marquee-sidecar-{Guid.NewGuid():N}.srt");
        File.WriteAllText(path, Srt);
        try
        {
            var file = new SidecarFile(path, "en", false, false, "English · file", new FileInfo(path).Length);
            Assert.Equal(SrtCues, SidecarReader.Read(file, Index));
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void A_missing_file_gives_no_cues_and_one_log_line()
    {
        var path = Path.Combine(Path.GetTempPath(), $"marquee-missing-{Guid.NewGuid():N}.srt");
        var log = new List<string>();
        var file = new SidecarFile(path, null, false, false, "Subtitles · file", 10);

        Assert.Empty(SidecarReader.Read(file, Index, log.Add));
        Assert.Single(log);
    }

    [Fact]
    public void One_bad_packet_keeps_the_other_cues()
    {
        var calls = 0;
        var log = new List<string>();
        IEnumerable<(TimeSpan Start, TimeSpan? Duration, string Text)> Decode(DemuxPacket p)
        {
            calls++;
            if (calls == 2) throw new InvalidDataException("bad");
            return [(p.Timestamp, TimeSpan.FromSeconds(1), "cue " + calls)];
        }

        const string srt =
            "1\r\n00:00:01,000 --> 00:00:02,000\r\na\r\n\r\n2\r\n00:00:03,000 --> 00:00:04,000\r\nb\r\n\r\n" +
            "3\r\n00:00:05,000 --> 00:00:06,000\r\nc\r\n";
        var cues = SidecarReader.Read(Utf8(srt), Index, Decode, log.Add);

        Assert.Equal(3, calls);
        Assert.Equal(2, cues.Count);
        Assert.Equal("Subtitle file: skipped 1 bad packet(s)", Assert.Single(log));
    }
}
