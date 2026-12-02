using Marquee.Core.Subtitles;

namespace Marquee.Core.Tests.Subtitles;

public class PicturePlacementTests
{
    private static void AssertRect(PixelRect expected, PixelRect actual)
    {
        Assert.Equal(expected.X, actual.X, 1e-6);
        Assert.Equal(expected.Y, actual.Y, 1e-6);
        Assert.Equal(expected.Width, actual.Width, 1e-6);
        Assert.Equal(expected.Height, actual.Height, 1e-6);
    }

    private static PixelRect One(PictureFrame frame, int cw, int ch, PixelRect image) =>
        Assert.Single(PicturePlacement.Place(frame, cw, ch, [image]));

    [Fact]
    public void PictureRect_letterboxes_and_pillarboxes()
    {
        AssertRect(new PixelRect(0, 60, 1920, 1080), PicturePlacement.PictureRect(1920, 1200, 1920, 1080)!.Value);
        AssertRect(new PixelRect(0, 291.666667, 1000, 416.666667), PicturePlacement.PictureRect(1000, 1000, 1920, 800)!.Value);
        Assert.Null(PicturePlacement.PictureRect(0, 1000, 1920, 1080));
        Assert.Null(PicturePlacement.PictureRect(1000, 1000, 0, 1080));
    }

    [Fact]
    public void A_1080p_canvas_on_a_4K_video_maps_per_axis()
    {
        var frame = new PictureFrame(new PixelRect(0, 60, 1920, 1080), 1920, 1200, 3840, 2160, 0);
        AssertRect(new PixelRect(660, 980, 600, 80), One(frame, 1920, 1080, new PixelRect(660, 920, 600, 80)));

        var half = new PictureFrame(new PixelRect(0, 30, 960, 540), 960, 600, 3840, 2160, 0);
        AssertRect(new PixelRect(330, 490, 300, 40), One(half, 1920, 1080, new PixelRect(660, 920, 600, 80)));
    }

    [Fact]
    public void A_dvd_canvas_maps_onto_its_picture()
    {
        var frame = new PictureFrame(new PixelRect(150, 0, 1620, 1080), 1920, 1080, 720, 480, 0);
        AssertRect(new PixelRect(375, 900, 1170, 90), One(frame, 720, 480, new PixelRect(100, 400, 520, 40)));
    }

    [Fact]
    public void A_cropped_encode_puts_bar_images_in_the_letterbox()
    {
        var frame = new PictureFrame(new PixelRect(0, 140, 1920, 800), 1920, 1080, 1920, 800, 0);
        AssertRect(new PixelRect(660, 950, 600, 80), One(frame, 1920, 1080, new PixelRect(660, 950, 600, 80)));
    }

    [Fact]
    public void An_image_outside_the_window_is_moved_inside()
    {
        var frame = new PictureFrame(new PixelRect(0, 0, 1920, 800), 1920, 800, 1920, 800, 0);
        AssertRect(new PixelRect(660, 720, 600, 80), One(frame, 1920, 1080, new PixelRect(660, 950, 600, 80)));
    }

    [Fact]
    public void The_bar_lifts_the_lower_images_together_and_leaves_signs()
    {
        PixelRect[] images = [new(660, 920, 600, 80), new(700, 850, 500, 60), new(760, 60, 400, 60)];

        var lifted = PicturePlacement.Place(
            new PictureFrame(new PixelRect(0, 0, 1920, 1080), 1920, 1080, 1920, 1080, 120), 1920, 1080, images);
        Assert.Equal(3, lifted.Count);
        AssertRect(new PixelRect(660, 880, 600, 80), lifted[0]);
        AssertRect(new PixelRect(700, 810, 500, 60), lifted[1]);
        AssertRect(images[2], lifted[2]);

        var flat = PicturePlacement.Place(
            new PictureFrame(new PixelRect(0, 0, 1920, 1080), 1920, 1080, 1920, 1080, 0), 1920, 1080, images);
        for (var i = 0; i < 3; i++) AssertRect(images[i], flat[i]);
    }

    [Fact]
    public void No_lift_when_the_images_clear_the_bar()
    {
        var frame = new PictureFrame(new PixelRect(0, 0, 1920, 1080), 1920, 1080, 1920, 1080, 120);
        var image = new PixelRect(660, 860, 600, 80); // bottom 940 <= 960
        AssertRect(image, One(frame, 1920, 1080, image));
    }

    [Fact]
    public void An_image_whose_top_is_at_the_middle_counts_as_lower()
    {
        var frame = new PictureFrame(new PixelRect(0, 0, 1920, 1080), 1920, 1080, 1920, 1080, 120);
        AssertRect(new PixelRect(100, 480, 600, 480), One(frame, 1920, 1080, new PixelRect(100, 540, 600, 480)));
    }

    [Fact]
    public void A_tall_lower_image_under_a_big_bar_is_lifted_no_higher_than_the_top()
    {
        // Top at the middle, 500 tall: under a 700 bar it would need a 660 lift, which would put its top above the window.
        var frame = new PictureFrame(new PixelRect(0, 0, 1920, 1080), 1920, 1080, 1920, 1080, 700);
        AssertRect(new PixelRect(100, 0, 600, 500), One(frame, 1920, 1080, new PixelRect(100, 540, 600, 500)));
    }

    [Theory]
    [InlineData(0, 1080, 1920, 1080)]
    [InlineData(1920, 0, 1920, 1080)]
    [InlineData(1920, 1080, 0, 1080)]
    [InlineData(1920, 1080, 1920, 0)]
    public void A_degenerate_canvas_or_coded_size_leaves_the_images_as_they_are(int cw, int ch, int codedW, int codedH)
    {
        var frame = new PictureFrame(new PixelRect(0, 60, 960, 540), 960, 660, codedW, codedH, 120);
        var image = new PixelRect(660, 920, 600, 80);
        AssertRect(image, One(frame, cw, ch, image));
    }

    [Theory]
    [InlineData(1939)] // 1.0099 of the coded aspect: within 1 %, per axis
    [InlineData(1901)] // 0.9901 of it: within 1 %, per axis
    public void A_canvas_just_inside_the_same_aspect_tolerance_maps_per_axis(int canvasWidth)
    {
        var frame = new PictureFrame(new PixelRect(0, 0, 1920, 1080), 1920, 1080, 1920, 1080, 0);
        double sx = 1920.0 / canvasWidth;
        AssertRect(new PixelRect(100 * sx, 900, 100 * sx, 100), One(frame, canvasWidth, 1080, new PixelRect(100, 900, 100, 100)));
    }

    [Theory]
    [InlineData(1940)] // 1.0104 of the coded aspect: past 1 %, one scale, centred vertically
    [InlineData(1900)] // 0.9896 of it: past 1 %, the same
    public void A_canvas_just_outside_the_same_aspect_tolerance_maps_with_one_scale(int canvasWidth)
    {
        var frame = new PictureFrame(new PixelRect(0, 0, 1920, 1080), 1920, 1080, 1920, 1080, 0);
        double s = 1920.0 / canvasWidth, oy = (1080 - 1080 * s) / 2;
        AssertRect(new PixelRect(100 * s, oy + 900 * s, 100 * s, 100 * s), One(frame, canvasWidth, 1080, new PixelRect(100, 900, 100, 100)));
    }
}
