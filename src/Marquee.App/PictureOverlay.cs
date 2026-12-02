using System.Runtime.InteropServices.WindowsRuntime;
using Marquee.Core.Subtitles;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;

namespace Marquee.App;

/// <summary>
/// Draws the current picture subtitle (PGS, VobSub) over the video: one <see cref="Image"/> per bitmap of the event, filled
/// from <see cref="PictureImage.ToBgraPremultiplied"/>, stretched (WinUI scales it linearly) onto the rectangles
/// <see cref="PicturePlacement.Place"/> gives for the window's <see cref="PictureFrame"/>. Nothing is brightened: the images
/// are SDR content, like the subtitle line. A <see cref="Canvas"/> over the whole window, not hit-testable; its element is
/// added to the root when constructed (the screen view makes it right after the subtitle line, in the same layer).
/// <para>
/// UI thread only. The images are made once per event; <see cref="Place"/> only moves and sizes them. The window calls it
/// again whenever the frame changes: a resize, full screen, another monitor, the video's size, and the bar showing or hiding
/// (the stats panel never moves them).
/// </para>
/// </summary>
sealed class PictureOverlay
{
    readonly Canvas _canvas;
    // The event on screen (or held until a frame places it), its id, and its images with the bitmaps they show.
    PictureEvent? _event;
    long? _id;
    readonly List<(PictureImage Source, Image Element)> _images = [];
    bool _closed;

    public PictureOverlay(Grid root)
    {
        _canvas = new Canvas { IsHitTestVisible = false, Visibility = Visibility.Collapsed };
        root.Children.Add(_canvas);
    }

    /// <summary>Where the images were last placed (host rectangles, in the event's image order); empty when nothing shows.</summary>
    public IReadOnlyList<PixelRect> Placed { get; private set; } = [];

    /// <summary>The overlay holds event <paramref name="id"/> (drawn, or waiting for a frame to place it).</summary>
    public bool IsShowing(long id) => _id == id;

    /// <summary>The id of the event the overlay holds (drawn, or waiting for a frame), or null when it holds none.</summary>
    public long? Id => _id;

    /// <summary>
    /// Shows event <paramref name="id"/>'s <paramref name="picture"/> placed in <paramref name="frame"/>, or hides the overlay
    /// for a null or clear picture (<paramref name="id"/> is then ignored). With no frame (the window or the video has no size yet) the event is held, undrawn, until
    /// <see cref="Place"/> gets one. Ignored once closed.
    /// </summary>
    public void Show(long id, PictureEvent? picture, PictureFrame? frame)
    {
        if (_closed) return;
        RemoveImages();
        if (picture is null || picture.IsClear)
        {
            Hide();
            return;
        }
        _event = picture;
        _id = id;
        foreach (var image in picture.Images)
        {
            // A WriteableBitmap needs a positive size; an empty rectangle draws nothing anyway.
            if (image.Width <= 0 || image.Height <= 0) continue;
            var bitmap = new WriteableBitmap(image.Width, image.Height);
            image.ToBgraPremultiplied().CopyTo(bitmap.PixelBuffer);
            bitmap.Invalidate();
            var element = new Image { Source = bitmap, Stretch = Stretch.Fill, IsHitTestVisible = false };
            _canvas.Children.Add(element);
            _images.Add((image, element));
        }
        Place(frame);
    }

    /// <summary>
    /// Places the held event's images for <paramref name="frame"/> (the window, the picture in it, and the bar's height). With
    /// no frame, or a frame with no picture area, the overlay hides but keeps the event for the next call.
    /// </summary>
    public void Place(PictureFrame? frame)
    {
        if (_closed || _event is not { } picture) return;
        if (frame is not { Picture.Width: > 0, Picture.Height: > 0 } f || _images.Count == 0)
        {
            Placed = [];
            _canvas.Visibility = Visibility.Collapsed;
            return;
        }
        var rects = PicturePlacement.Place(f, picture.CanvasWidth, picture.CanvasHeight,
            [.. _images.Select(i => new PixelRect(i.Source.X, i.Source.Y, i.Source.Width, i.Source.Height))]);
        for (int i = 0; i < _images.Count; i++)
        {
            var (element, r) = (_images[i].Element, rects[i]);
            Canvas.SetLeft(element, r.X);
            Canvas.SetTop(element, r.Y);
            element.Width = r.Width;
            element.Height = r.Height;
        }
        Placed = rects;
        _canvas.Visibility = Visibility.Visible;
    }

    public void Close()
    {
        if (_closed) return;
        RemoveImages();
        Hide();
        _closed = true;
    }

    void Hide()
    {
        _event = null;
        _id = null;
        Placed = [];
        _canvas.Visibility = Visibility.Collapsed;
    }

    void RemoveImages()
    {
        _images.Clear();
        _canvas.Children.Clear();
    }
}
