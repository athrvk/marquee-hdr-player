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
    public void A_null_id_parses_to_null()
    {
        Assert.Null(CueId.Parse(null!));
    }
}
