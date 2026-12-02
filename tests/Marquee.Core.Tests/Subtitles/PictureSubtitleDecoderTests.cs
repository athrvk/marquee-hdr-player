using System.Text;
using Marquee.Core.Demux;
using Marquee.Core.IO;
using Marquee.Core.Subtitles;
using Marquee.Core.Tests.Fixtures;
using static Marquee.Core.Tests.Fixtures.PgsSup;

namespace Marquee.Core.Tests.Subtitles;

public class PictureSubtitleDecoderTests
{
    private const int Tolerance = 3;

    private static StreamInfo PgsStream(int index = 2) => new(
        index, StreamKind.Subtitle, "hdmv_pgs_subtitle", "eng", null, false, false, false, false, false,
        0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, [], null);

    private static DemuxPacket Packet(byte[] data, double seconds, int stream = 2) =>
        new(stream, data, TimeSpan.FromSeconds(seconds), null, TimeSpan.Zero, true);

    private static PictureSubtitleDecoder NewPgsDecoder() => new(PgsStream(), 320, 180);

    private static (byte B, byte G, byte R, byte A) Pixel(PictureImage image, int x, int y)
    {
        var bgra = image.ToBgraPremultiplied();
        var at = (y * image.Width + x) * 4;
        return (bgra[at], bgra[at + 1], bgra[at + 2], bgra[at + 3]);
    }

    private static void AssertNear((byte B, byte G, byte R, byte A) expected, (byte B, byte G, byte R, byte A) actual)
    {
        Assert.True(Math.Abs(expected.B - actual.B) <= Tolerance && Math.Abs(expected.G - actual.G) <= Tolerance &&
                    Math.Abs(expected.R - actual.R) <= Tolerance && Math.Abs(expected.A - actual.A) <= Tolerance,
            $"expected BGRA {expected} ±{Tolerance}, got {actual}");
    }

    private static (int X, int Y, int W, int H) Rect(PictureImage i) => (i.X, i.Y, i.Width, i.Height);

    [Fact]
    public void Handles_only_pgs_and_vobsub()
    {
        Assert.True(PictureSubtitleDecoder.Handles("hdmv_pgs_subtitle"));
        Assert.True(PictureSubtitleDecoder.Handles("dvd_subtitle"));
        Assert.False(PictureSubtitleDecoder.Handles("subrip"));
        Assert.False(PictureSubtitleDecoder.Handles("dvb_subtitle"));
        Assert.False(PictureSubtitleDecoder.Handles(null));
    }

    [Fact]
    public void A_display_set_gives_one_event_with_its_canvas_and_rectangle()
    {
        using var decoder = NewPgsDecoder();
        var packet = Packet(Payload(DisplaySet.Show(TimeSpan.FromSeconds(1), Palette, Bottom)), 1.25);

        var e = Assert.Single(decoder.Decode(packet));

        Assert.Equal(2, e.StreamIndex);
        Assert.Equal(packet.Timestamp, e.Start);
        Assert.Null(e.Duration);
        Assert.Equal((1920, 1080), (e.CanvasWidth, e.CanvasHeight));
        Assert.False(e.IsClear);
        var image = Assert.Single(e.Images);
        Assert.Equal((660, 900, 600, 80), Rect(image));
        Assert.Equal(600 * 80, image.Indices.Length);
        Assert.Equal(e.SizeBytes, image.SizeBytes);
    }

    [Fact]
    public void Two_objects_give_two_images()
    {
        using var decoder = NewPgsDecoder();

        var e = Assert.Single(decoder.Decode(Packet(Payload(DisplaySet.Show(TimeSpan.FromSeconds(3), Palette, Bottom, Top)), 3)));

        Assert.Equal(
            new HashSet<(int, int, int, int)> { (660, 900, 600, 80), (760, 60, 400, 60) },
            e.Images.Select(Rect).ToHashSet());
    }

    [Fact]
    public void Colours_are_the_palettes_and_alpha_is_premultiplied()
    {
        using var decoder = NewPgsDecoder();

        var e = Assert.Single(decoder.Decode(Packet(Payload(DisplaySet.Show(TimeSpan.FromSeconds(3), Palette, Bottom, Top)), 3)));

        var bottom = Assert.Single(e.Images, i => i.Y == 900);
        AssertNear((255, 255, 255, 255), Pixel(bottom, 0, 0));
        AssertNear((255, 255, 255, 255), Pixel(bottom, 599, 39));
        AssertNear((128, 128, 128, 128), Pixel(bottom, 0, 40));
        AssertNear((128, 128, 128, 128), Pixel(bottom, 599, 79));

        var top = Assert.Single(e.Images, i => i.Y == 60);
        var red = Pixel(top, 200, 30);
        Assert.True(red.R >= 252 && red.G <= 3 && red.B <= 3 && red.A == 255, $"expected red, got BGRA {red}");
    }

    [Fact]
    public void A_clear_gives_an_event_with_no_images()
    {
        using var decoder = NewPgsDecoder();
        Assert.Single(decoder.Decode(Packet(Payload(DisplaySet.Show(TimeSpan.FromSeconds(1), Palette, Bottom)), 1)));

        var e = Assert.Single(decoder.Decode(Packet(Payload(DisplaySet.Clear(TimeSpan.FromSeconds(2), Bottom), compositionNumber: 1), 2)));

        Assert.True(e.IsClear);
        Assert.Empty(e.Images);
        Assert.Equal(0, e.SizeBytes);
        Assert.Equal(TimeSpan.FromSeconds(2), e.Start);
        Assert.Null(e.Duration);
    }

    [Fact]
    public void A_palette_update_gives_a_new_event_with_the_new_colours()
    {
        using var decoder = NewPgsDecoder();
        var shown = Assert.Single(decoder.Decode(Packet(Payload(DisplaySet.Show(TimeSpan.FromSeconds(1), Palette, Bottom)), 1)));
        AssertNear((255, 255, 255, 255), Pixel(Assert.Single(shown.Images), 0, 0));

        IReadOnlyList<Entry> faded = [new(1, 235, 128, 128, 128), Palette[1], Palette[2]];
        var update = Payload(DisplaySet.PaletteUpdate(TimeSpan.FromSeconds(2), faded, Bottom), compositionNumber: 1);
        var e = Assert.Single(decoder.Decode(Packet(update, 2)));

        Assert.Equal(TimeSpan.FromSeconds(2), e.Start);
        var image = Assert.Single(e.Images);
        Assert.Equal((660, 900, 600, 80), Rect(image));
        AssertNear((128, 128, 128, 128), Pixel(image, 0, 0));
    }

    [Fact]
    public void Garbage_throws_InvalidDataException_or_gives_nothing()
    {
        var random = new byte[64];
        new Random(8).NextBytes(random);
        var show = Payload(DisplaySet.Show(TimeSpan.FromSeconds(1), Palette, Bottom));
        var cutPcs = show[..8]; // the PCS declares 19 payload bytes; 5 follow

        foreach (var data in new[] { random, cutPcs })
        {
            using var decoder = NewPgsDecoder();
            try
            {
                Assert.Empty(decoder.Decode(Packet(data, 1)));
            }
            catch (InvalidDataException)
            {
                // A rejected packet: the one exception type allowed.
            }
        }
    }

    [Fact]
    public void ToBgraPremultiplied_maps_an_index_past_the_palette_to_transparent()
    {
        var image = new PictureImage(0, 0, 3, 1, [0, 1, 7], [0xFF112233, 0x80FFFFFF]);

        var bgra = image.ToBgraPremultiplied();

        Assert.Equal(new byte[] { 0x33, 0x22, 0x11, 0xFF, 128, 128, 128, 128, 0, 0, 0, 0 }, bgra);
        Assert.Equal(3 + 4 * 2, image.SizeBytes);
    }

    private static List<PictureEvent> DecodeStream(string path, int streamIndex, Func<StreamInfo, StreamInfo>? adjust = null,
        int fallbackWidth = 320, int fallbackHeight = 180)
    {
        using var source = new FileByteSource(path);
        using var demuxer = MediaDemuxer.Open(source);
        var stream = demuxer.Streams[streamIndex];
        using var decoder = new PictureSubtitleDecoder(adjust is null ? stream : adjust(stream), fallbackWidth, fallbackHeight);
        var events = new List<PictureEvent>();
        while (demuxer.TryReadPacket(out var packet))
            if (packet.StreamIndex == streamIndex) events.AddRange(decoder.Decode(packet));
        return events;
    }

    [FfmpegFact]
    public void The_pgs_fixture_decodes_through_the_demuxer()
    {
        var path = SyntheticClips.PicturePgsMkv();

        var a = DecodeStream(path, 2);
        Assert.Equal([1.0, 3.0, 5.0], a.Select(e => e.Start.TotalSeconds));
        Assert.Equal([false, false, true], a.Select(e => e.IsClear));
        Assert.Single(a[0].Images);
        Assert.Equal(2, a[1].Images.Count);

        var b = DecodeStream(path, 3);
        Assert.Equal([2.0, 4.0], b.Select(e => e.Start.TotalSeconds));
        Assert.Equal([false, true], b.Select(e => e.IsClear));
        Assert.Equal((760, 920, 400, 60), Rect(Assert.Single(b[0].Images)));

        Assert.All(a.Concat(b), e =>
        {
            Assert.Null(e.Duration);
            Assert.Equal((1920, 1080), (e.CanvasWidth, e.CanvasHeight));
        });
    }

    [FfmpegFact]
    public void The_vobsub_fixture_has_durations_and_its_images()
    {
        var events = DecodeStream(SyntheticClips.PictureVobSubMkv(), 2);

        Assert.Equal([1.0, 3.0], events.Select(e => e.Start.TotalSeconds));
        Assert.All(events, e =>
        {
            Assert.NotNull(e.Duration);
            Assert.InRange(e.Duration!.Value.TotalSeconds, 1.9, 2.1);
            Assert.Equal((1920, 1080), (e.CanvasWidth, e.CanvasHeight));
            Assert.False(e.IsClear);
        });

        var both = events[1].Images;
        int left = both.Min(i => i.X), top = both.Min(i => i.Y);
        int right = both.Max(i => i.X + i.Width), bottom = both.Max(i => i.Y + i.Height);
        Assert.InRange(left, 658, 662);
        Assert.InRange(top, 58, 62);
        Assert.InRange(right - left, 598, 602);
        Assert.InRange(bottom - top, 918, 922);

        // The 1 s event: a pixel of the bottom image's first row (canvas y 900).
        var image = Assert.Single(events[0].Images, i => i.Y <= 900 && i.Y + i.Height > 900);
        var white = Pixel(image, 960 - image.X, 900 - image.Y);
        Assert.True(white.B >= 240 && white.G >= 240 && white.R >= 240 && white.A == 255, $"expected white, got BGRA {white}");
    }

    [FfmpegFact]
    public void A_zero_canvas_falls_back_to_the_given_size()
    {
        static StreamInfo WithoutSize(StreamInfo s)
        {
            var lines = Encoding.ASCII.GetString(s.ExtraData).Split('\n');
            Assert.Contains(lines, l => l.StartsWith("size:", StringComparison.Ordinal));
            var kept = string.Join('\n', lines.Where(l => !l.StartsWith("size:", StringComparison.Ordinal)));
            return s with { ExtraData = Encoding.ASCII.GetBytes(kept) };
        }

        var events = DecodeStream(SyntheticClips.PictureVobSubMkv(), 2, WithoutSize, 320, 180);

        Assert.NotEmpty(events);
        Assert.All(events, e => Assert.Equal((320, 180), (e.CanvasWidth, e.CanvasHeight)));
    }
}
