using Marquee.Core.Subtitles;

namespace Marquee.Core.Tests.Subtitles;

public class CueIdTests
{
    [Fact]
    public void Text_ids_are_unchanged()
    {
        var timed = SubtitleCue.FromDecoded(3, TimeSpan.FromSeconds(2), TimeSpan.FromSeconds(1), "x");
        Assert.Equal("3:20000000:7", CueId.Format(timed, 7));

        var open = SubtitleCue.FromDecoded(3, TimeSpan.FromSeconds(2), null, "x");
        Assert.Equal("3:20000000:8:open", CueId.Format(open, 8));

        Assert.Equal(new CueIdInfo(3, TimeSpan.FromSeconds(2), true, null, false), CueId.Parse("3:20000000:8:open"));
        Assert.Equal(new CueIdInfo(3, TimeSpan.FromSeconds(2), false, null, false), CueId.Parse("3:20000000:7"));
    }

    [Fact]
    public void Picture_and_clear_ids_round_trip()
    {
        var cues = new[]
        {
            SubtitleCue.FromPicture(4, TimeSpan.FromSeconds(5), null, 12, clear: false),
            SubtitleCue.FromPicture(4, TimeSpan.FromSeconds(5), TimeSpan.FromSeconds(2), 12, clear: false),
            SubtitleCue.FromPicture(9, TimeSpan.FromMilliseconds(1234), null, 13, clear: true),
            SubtitleCue.FromPicture(9, TimeSpan.Zero, TimeSpan.FromSeconds(1), long.MaxValue, clear: true),
        };
        int serial = 1;
        foreach (var cue in cues)
        {
            var id = CueId.Format(cue, serial++);
            Assert.Equal(new CueIdInfo(cue.StreamIndex, cue.Start, cue.OpenEnded, cue.PictureId, cue.IsClear), CueId.Parse(id));
        }

        Assert.Equal("4:50000000:1:pic12:open", CueId.Format(cues[0], 1));
        Assert.Equal("4:50000000:2:pic12", CueId.Format(cues[1], 2));
        Assert.Equal("9:12340000:3:clear13:open", CueId.Format(cues[2], 3));
    }

    [Theory]
    [InlineData("")]
    [InlineData("a:b")]
    [InlineData("3:x:1")]
    [InlineData("3:20000000")]
    [InlineData("3:20000000:")]
    [InlineData("3:20000000:1:")]
    [InlineData("3:20000000:1:pic")]
    [InlineData("3:20000000:1:picx")]
    [InlineData("3:20000000:1:clear")]
    [InlineData("3:20000000:1:open:pic4")]
    [InlineData("3:20000000:1:open:open")]
    [InlineData("3:20000000:1:pic4:open:open")]
    [InlineData("3:20000000:1:pic4:clear4")]
    [InlineData("3:20000000:1:closed")]
    [InlineData(" 3:20000000:1")]
    [InlineData("-3:20000000:1")]
    public void A_malformed_id_parses_to_null(string id)
    {
        Assert.Null(CueId.Parse(id));
    }

    [Fact]
    public void Epoch_zero_ids_are_unchanged()
    {
        var cue = SubtitleCue.FromDecoded(3, TimeSpan.FromSeconds(2), TimeSpan.FromSeconds(1), "x");
        Assert.Equal("3:20000000:7", CueId.Format(cue, 7));
        Assert.Equal("3:20000000:7", CueId.Format(cue, 7, epoch: 0));
        Assert.Equal(0, CueId.Parse("3:20000000:7")!.Value.Epoch);
    }

    [Fact]
    public void Epoch_ids_round_trip()
    {
        var text = SubtitleCue.FromDecoded(3, TimeSpan.FromSeconds(2), TimeSpan.FromSeconds(1), "x");
        Assert.Equal("3:20000000:7:e2", CueId.Format(text, 7, epoch: 2));
        Assert.Equal(new CueIdInfo(3, TimeSpan.FromSeconds(2), false, null, false, 2), CueId.Parse("3:20000000:7:e2"));

        var picture = SubtitleCue.FromPicture(4, TimeSpan.FromSeconds(5), null, 5, clear: false);
        var id = CueId.Format(picture, 9, epoch: 2);
        Assert.Equal("4:50000000:9:e2:pic5:open", id);
        Assert.Equal(new CueIdInfo(4, TimeSpan.FromSeconds(5), true, 5, false, 2), CueId.Parse(id));

        var clear = SubtitleCue.FromPicture(4, TimeSpan.FromSeconds(6), TimeSpan.FromSeconds(1), 6, clear: true);
        Assert.Equal(new CueIdInfo(4, TimeSpan.FromSeconds(6), false, 6, true, 11), CueId.Parse(CueId.Format(clear, 1, epoch: 11)));

        var open = SubtitleCue.FromDecoded(3, TimeSpan.FromSeconds(2), null, "x");
        Assert.Equal("3:20000000:8:e1:open", CueId.Format(open, 8, epoch: 1));
        Assert.Equal(new CueIdInfo(3, TimeSpan.FromSeconds(2), true, null, false, 1), CueId.Parse("3:20000000:8:e1:open"));
    }

    [Fact]
    public void A_negative_content_start_round_trips()
    {
        // A cue that straddles the origin keeps its content start in its id (the clamp moves only its placement).
        var cue = SubtitleCue.FromPicture(2, TimeSpan.FromMilliseconds(-1500), null, 7, clear: false);
        var id = CueId.Format(cue, 3, epoch: 1);
        Assert.Equal("2:-15000000:3:e1:pic7:open", id);
        Assert.Equal(new CueIdInfo(2, TimeSpan.FromMilliseconds(-1500), true, 7, false, 1), CueId.Parse(id));
        Assert.Equal(TimeSpan.FromMilliseconds(-1500), CueId.Parse(CueId.Format(cue, 3))!.Value.Start);
    }

    [Theory]
    [InlineData("3:20000000:7:e0")]
    [InlineData("3:20000000:7:ex")]
    [InlineData("3:20000000:7:e")]
    [InlineData("3:20000000:7:e-1")]
    [InlineData("3:20000000:7:e+1")]
    [InlineData("3:20000000:7:e1:e2")]
    [InlineData("3:20000000:7:e1:pic5:e2")]
    [InlineData("3:20000000:7:pic5:e1")]
    [InlineData("3:20000000:7:e1:open:pic5")]
    [InlineData("3:20000000:7:e1:pic5:open:open")]
    public void Malformed_epochs_parse_to_null(string id)
    {
        Assert.Null(CueId.Parse(id));
    }

    [Fact]
    public void A_null_id_parses_to_null()
    {
        Assert.Null(CueId.Parse(null!));
    }
}
