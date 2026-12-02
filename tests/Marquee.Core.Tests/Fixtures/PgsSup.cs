namespace Marquee.Core.Tests.Fixtures;

/// <summary>
/// Writes PGS (Blu-ray picture subtitle) display sets: as a raw <c>.sup</c> stream (<see cref="Build"/>), or as one display
/// set's segments without the <c>PG</c> + PTS + DTS prefix (<see cref="Payload"/>), the form a Matroska block carries.
/// Each object is a rectangle of solid horizontal bands of palette indices.
/// </summary>
public static class PgsSup
{
    private const byte PaletteSegment = 0x14;
    private const byte ObjectSegment = 0x15;
    private const byte PresentationSegment = 0x16;
    private const byte WindowSegment = 0x17;
    private const byte EndSegment = 0x80;

    /// <summary>One palette entry: its index and its colour as limited-range Y, Cr, Cb with alpha A.</summary>
    public sealed record Entry(byte Index, byte Y, byte Cr, byte Cb, byte A);

    /// <summary>One object (and its window) at (X, Y) on the canvas; <paramref name="Bands"/> fill it top to bottom.</summary>
    public sealed record Picture(int X, int Y, int Width, int Height, IReadOnlyList<(int Rows, byte Index)> Bands);

    public enum SetKind { Show, Clear, PaletteUpdate }

    // The picture-subtitle fixture recipe (SyntheticClips.PicturePgsMkv): a 1920x1080 canvas and three colours.
    public const int CanvasWidth = 1920;
    public const int CanvasHeight = 1080;

    /// <summary>1 white, 2 half white (alpha 128), 3 BT.709 red.</summary>
    public static readonly IReadOnlyList<Entry> Palette =
        [new(1, 235, 128, 128, 255), new(2, 235, 128, 128, 128), new(3, 63, 240, 102, 255)];

    /// <summary>Track A's bottom image: rows 0-39 in index 1, rows 40-79 in index 2.</summary>
    public static readonly Picture Bottom = new(660, 900, 600, 80, [(40, 1), (40, 2)]);

    /// <summary>Track A's top image, in index 3.</summary>
    public static readonly Picture Top = new(760, 60, 400, 60, [(60, 3)]);

    /// <summary>Track B's ("English SDH") image, in index 3.</summary>
    public static readonly Picture Sdh = new(760, 920, 400, 60, [(60, 3)]);

    /// <summary>Track A: the bottom image at 1 s, the bottom and top images at 3 s, a clear at 5 s.</summary>
    public static byte[] TrackA() => Build(CanvasWidth, CanvasHeight,
        DisplaySet.Show(TimeSpan.FromSeconds(1), Palette, Bottom),
        DisplaySet.Show(TimeSpan.FromSeconds(3), Palette, Bottom, Top),
        DisplaySet.Clear(TimeSpan.FromSeconds(5), Bottom, Top));

    /// <summary>Track B: <see cref="Sdh"/> at 2 s, a clear at 4 s.</summary>
    public static byte[] TrackB() => Build(CanvasWidth, CanvasHeight,
        DisplaySet.Show(TimeSpan.FromSeconds(2), Palette, Sdh),
        DisplaySet.Clear(TimeSpan.FromSeconds(4), Sdh));

    /// <summary>One display set at <paramref name="At"/>.</summary>
    public sealed record DisplaySet(TimeSpan At, SetKind Kind, IReadOnlyList<Entry> Palette, IReadOnlyList<Picture> Pictures)
    {
        /// <summary>An epoch start with its palette, one window per picture (equal to its rectangle) and the pictures.</summary>
        public static DisplaySet Show(TimeSpan at, IReadOnlyList<Entry> palette, params Picture[] pictures) =>
            new(at, SetKind.Show, palette, pictures);

        /// <summary>A normal composition with no objects; the windows of <paramref name="shown"/> are listed.</summary>
        public static DisplaySet Clear(TimeSpan at, params Picture[] shown) => new(at, SetKind.Clear, [], shown);

        /// <summary>A normal composition with <c>palette_update_flag</c> set, the same objects and the new palette.</summary>
        public static DisplaySet PaletteUpdate(TimeSpan at, IReadOnlyList<Entry> palette, params Picture[] shown) =>
            new(at, SetKind.PaletteUpdate, palette, shown);
    }

    /// <summary>A raw <c>.sup</c> stream of <paramref name="sets"/> on a <paramref name="width"/> x <paramref name="height"/> canvas.</summary>
    public static byte[] Build(int width, int height, params DisplaySet[] sets)
    {
        var output = new List<byte>();
        for (var n = 0; n < sets.Length; n++)
        {
            var pts90k = (uint)Math.Round(sets[n].At.TotalSeconds * 90_000);
            foreach (var (type, payload) in Segments(sets[n], n, width, height))
            {
                output.Add((byte)'P'); output.Add((byte)'G');
                U32(output, pts90k);
                U32(output, 0); // DTS
                output.Add(type);
                U16(output, payload.Count);
                output.AddRange(payload);
            }
        }
        return [.. output];
    }

    /// <summary>
    /// One display set's segments (type, 16-bit size, payload each), without the 10-byte <c>PG</c> + PTS + DTS prefix of a
    /// <c>.sup</c> segment header: what a Matroska block carries. <paramref name="compositionNumber"/> is the PCS's.
    /// </summary>
    public static byte[] Payload(DisplaySet set, int width = 1920, int height = 1080, int compositionNumber = 0)
    {
        var output = new List<byte>();
        foreach (var (type, payload) in Segments(set, compositionNumber, width, height))
        {
            output.Add(type);
            U16(output, payload.Count);
            output.AddRange(payload);
        }
        return [.. output];
    }

    private static IEnumerable<(byte Type, List<byte> Payload)> Segments(DisplaySet set, int compositionNumber, int width, int height)
    {
        var objects = set.Kind == SetKind.Clear ? [] : set.Pictures;
        yield return (PresentationSegment, Pcs(set.Kind, objects, compositionNumber, width, height));
        if (set.Kind != SetKind.PaletteUpdate) yield return (WindowSegment, Wds(set.Pictures));
        if (set.Kind != SetKind.Clear) yield return (PaletteSegment, Pds(set.Palette));
        if (set.Kind == SetKind.Show)
            for (var i = 0; i < set.Pictures.Count; i++) yield return (ObjectSegment, Ods(i, set.Pictures[i]));
        yield return (EndSegment, []);
    }

    private static List<byte> Pcs(SetKind kind, IReadOnlyList<Picture> objects, int compositionNumber, int width, int height)
    {
        var p = new List<byte>();
        U16(p, width); U16(p, height);
        p.Add(0x10); // frame rate
        U16(p, compositionNumber);
        p.Add(kind == SetKind.Show ? (byte)0x80 : (byte)0x00); // composition state: epoch start or normal
        p.Add(kind == SetKind.PaletteUpdate ? (byte)0x80 : (byte)0x00); // palette_update_flag
        p.Add(0); // palette id
        p.Add((byte)objects.Count);
        for (var i = 0; i < objects.Count; i++)
        {
            U16(p, i); // object id
            p.Add((byte)i); // window id
            p.Add(0); // not cropped, not forced
            U16(p, objects[i].X); U16(p, objects[i].Y);
        }
        return p;
    }

    private static List<byte> Wds(IReadOnlyList<Picture> windows)
    {
        var p = new List<byte> { (byte)windows.Count };
        for (var i = 0; i < windows.Count; i++)
        {
            p.Add((byte)i);
            U16(p, windows[i].X); U16(p, windows[i].Y); U16(p, windows[i].Width); U16(p, windows[i].Height);
        }
        return p;
    }

    private static List<byte> Pds(IReadOnlyList<Entry> palette)
    {
        var p = new List<byte> { 0, 0 }; // palette id, version
        foreach (var e in palette) { p.Add(e.Index); p.Add(e.Y); p.Add(e.Cr); p.Add(e.Cb); p.Add(e.A); }
        return p;
    }

    private static List<byte> Ods(int id, Picture picture)
    {
        var rle = Rle(picture);
        var p = new List<byte>();
        U16(p, id);
        p.Add(0); // version
        p.Add(0xC0); // first and last fragment
        var length = rle.Count + 4; // the stored length counts width and height
        p.Add((byte)(length >> 16)); U16(p, length & 0xFFFF);
        U16(p, picture.Width); U16(p, picture.Height);
        p.AddRange(rle);
        return p;
    }

    /// <summary>Each row is one solid run of its band's index, then the end-of-line code <c>00 00</c>.</summary>
    private static List<byte> Rle(Picture picture)
    {
        if (picture.Bands.Sum(b => b.Rows) != picture.Height)
            throw new ArgumentException("the bands must cover the picture's height", nameof(picture));
        var rle = new List<byte>();
        foreach (var (rows, index) in picture.Bands)
            for (var r = 0; r < rows; r++)
            {
                Run(rle, picture.Width, index);
                rle.Add(0x00); rle.Add(0x00);
            }
        return rle;
    }

    private static void Run(List<byte> rle, int length, byte index)
    {
        if (length is < 1 or > 16383) throw new ArgumentOutOfRangeException(nameof(length));
        if (index != 0 && length < 3)
        {
            for (var i = 0; i < length; i++) rle.Add(index);
            return;
        }
        rle.Add(0x00);
        var colour = index != 0 ? 0x80 : 0x00;
        if (length < 64)
        {
            rle.Add((byte)(colour | length));
        }
        else
        {
            rle.Add((byte)(colour | 0x40 | (length >> 8)));
            rle.Add((byte)length);
        }
        if (index != 0) rle.Add(index);
    }

    private static void U16(List<byte> b, int v) { b.Add((byte)(v >> 8)); b.Add((byte)v); }

    private static void U32(List<byte> b, uint v) { b.Add((byte)(v >> 24)); b.Add((byte)(v >> 16)); b.Add((byte)(v >> 8)); b.Add((byte)v); }
}
