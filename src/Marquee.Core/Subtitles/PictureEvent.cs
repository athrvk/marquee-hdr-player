namespace Marquee.Core.Subtitles;

/// <summary>
/// One bitmap of a picture subtitle: its rectangle on the canvas, its pixels as palette indices (row-major,
/// <c>Width*Height</c> bytes) and its palette as straight (not premultiplied) ARGB, <c>0xAARRGGBB</c>, as FFmpeg gives it.
/// </summary>
public sealed record PictureImage(int X, int Y, int Width, int Height, byte[] Indices, uint[] Palette)
{
    public long SizeBytes => Indices.Length + 4L * Palette.Length;

    /// <summary>
    /// The pixels as premultiplied BGRA8 (<c>Width*Height*4</c> bytes), what <c>WriteableBitmap</c> takes:
    /// <c>c' = (c*a + 127) / 255</c>. An index past the palette is transparent.
    /// </summary>
    public byte[] ToBgraPremultiplied()
    {
        var bgra = new byte[Indices.Length * 4];
        for (var i = 0; i < Indices.Length; i++)
        {
            int index = Indices[i];
            if (index >= Palette.Length) continue; // stays transparent
            var argb = Palette[index];
            var a = argb >> 24;
            if (a == 0) continue;
            var at = i * 4;
            bgra[at] = Premultiply(argb & 0xFF, a);
            bgra[at + 1] = Premultiply((argb >> 8) & 0xFF, a);
            bgra[at + 2] = Premultiply((argb >> 16) & 0xFF, a);
            bgra[at + 3] = (byte)a;
        }
        return bgra;
    }

    private static byte Premultiply(uint c, uint a) => (byte)((c * a + 127) / 255);
}

/// <summary>
/// A decoded picture subtitle event (PGS, VobSub). No images means a clear. <see cref="Start"/> is in the packet's time
/// domain (the source shifts it); <see cref="Duration"/> is null when the stream gives none (PGS: open-ended until the
/// next event). The canvas is the size the images' rectangles are placed on.
/// </summary>
public sealed record PictureEvent(int StreamIndex, TimeSpan Start, TimeSpan? Duration, int CanvasWidth, int CanvasHeight,
    IReadOnlyList<PictureImage> Images)
{
    public bool IsClear => Images.Count == 0;

    public long SizeBytes => Images.Sum(i => i.SizeBytes);
}
