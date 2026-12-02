namespace Marquee.Core.Subtitles;

/// <summary>A rectangle in pixels (device-independent units for the host, canvas pixels for a subtitle canvas).</summary>
public readonly record struct PixelRect(double X, double Y, double Width, double Height)
{
    public double Bottom => Y + Height;
}

/// <summary>
/// Where the picture is and what covers it: <paramref name="Picture"/>, the host (window) size, the video's coded size,
/// and the bar's height (0 when hidden).
/// </summary>
public readonly record struct PictureFrame(
    PixelRect Picture, double HostWidth, double HostHeight, int CodedWidth, int CodedHeight, double BarHeight);

/// <summary>
/// The pure maths that puts picture subtitles (PGS, VobSub) where the disc put them, scaled to the picture, then moved
/// inside the window and lifted above the bottom bar.
/// </summary>
public static class PicturePlacement
{
    /// <summary>A canvas whose aspect is within this fraction of the coded size's is mapped per axis onto the picture.</summary>
    public const double SameAspectTolerance = 0.01;

    /// <summary>The natural video size fitted uniformly into the host, centred; null when either size is not positive.</summary>
    public static PixelRect? PictureRect(double hostWidth, double hostHeight, double videoWidth, double videoHeight)
    {
        if (!(hostWidth > 0) || !(hostHeight > 0) || !(videoWidth > 0) || !(videoHeight > 0)) return null;
        var scale = Math.Min(hostWidth / videoWidth, hostHeight / videoHeight);
        var w = videoWidth * scale;
        var h = videoHeight * scale;
        return new PixelRect((hostWidth - w) / 2, (hostHeight - h) / 2, w, h);
    }

    /// <summary>
    /// Canvas rectangles to host rectangles (same order), moved inside the host, then lifted (never past the host's top).
    /// </summary>
    public static IReadOnlyList<PixelRect> Place(PictureFrame frame, int canvasWidth, int canvasHeight, IReadOnlyList<PixelRect> images)
    {
        if (canvasWidth <= 0 || canvasHeight <= 0 || frame.CodedWidth <= 0 || frame.CodedHeight <= 0)
            return images.ToArray();

        var p = frame.Picture;
        double sx, sy, ox = p.X, oy = p.Y;
        var canvasAspect = (double)canvasWidth / canvasHeight;
        var codedAspect = (double)frame.CodedWidth / frame.CodedHeight;
        if (Math.Abs(canvasAspect / codedAspect - 1) <= SameAspectTolerance)
        {
            sx = p.Width / canvasWidth;
            sy = p.Height / canvasHeight;
        }
        else
        {
            sx = sy = p.Width / canvasWidth;
            oy = p.Y + (p.Height - canvasHeight * sy) / 2; // canvas centred vertically on the picture
        }

        var result = new PixelRect[images.Count];
        for (var i = 0; i < images.Count; i++)
        {
            var r = images[i];
            var w = r.Width * sx;
            var h = r.Height * sy;
            result[i] = new PixelRect(
                Inside(ox + r.X * sx, w, frame.HostWidth), Inside(oy + r.Y * sy, h, frame.HostHeight), w, h);
        }

        if (frame.BarHeight > 0)
        {
            var limit = frame.HostHeight - frame.BarHeight;
            var bottom = double.NegativeInfinity;
            for (var i = 0; i < images.Count; i++)
                if (images[i].Y >= canvasHeight / 2.0) bottom = Math.Max(bottom, result[i].Bottom);
            var lift = Math.Max(0, bottom - limit); // -infinity (no lower image) gives 0
            if (lift > 0)
                for (var i = 0; i < images.Count; i++)
                    // Never above the window's top (an image taller than the window keeps the centring Inside gave it).
                    if (images[i].Y >= canvasHeight / 2.0)
                        result[i] = result[i] with { Y = Math.Max(result[i].Y - lift, Math.Min(result[i].Y, 0)) };
        }

        return result;
    }

    /// <summary>Clamps a start so [start, start+size] lies in [0, host]; centres when the size exceeds the host.</summary>
    private static double Inside(double start, double size, double host) =>
        size > host ? (host - size) / 2 : Math.Clamp(start, 0, host - size);
}
