using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace ArkPet.Windows.Media;

internal readonly record struct PhotoLayer(BitmapSource Preview, FrameClip Clip, Rect Destination, double AnchorX,
    bool Flipped, bool HoldLastFrame)
{
    internal static PhotoLayer Create(BitmapSource preview, FrameClip clip, Rect restingBounds, Point anchor,
        double xPercent, double yPercent, bool flipped, bool holdLastFrame)
    {
        double size = restingBounds is { IsEmpty: false, Height: > 0 }
            ? Math.Min(300, 140 / restingBounds.Height)
            : 215;
        double x = xPercent * PhotoComposition.Width / 100;
        double y = yPercent * PhotoComposition.Height / 100;
        return new PhotoLayer(preview, clip, new Rect(x - anchor.X * size, y - anchor.Y * size, size, size),
            x, flipped, holdLastFrame);
    }

    internal BitmapSource FrameAt(int outputIndex, int outputFps)
    {
        if (outputFps == 0)
        {
            return Preview;
        }

        int frame = outputIndex * Clip.Fps / outputFps;
        return Clip.Frames[HoldLastFrame ? Math.Min(frame, Clip.Frames.Length - 1) : frame % Clip.Frames.Length];
    }
}

internal sealed class PhotoComposition(PhotoLayer[] layers)
{
    internal const int Width = 960;
    internal const int Height = 540;
    private static readonly Rect Bounds = new(0, 0, Width, Height);
    private readonly IReadOnlyList<PhotoLayer> _layers = layers;

    internal DrawingGroup Draw(int frame = 0, int fps = 0, Color? background = null)
    {
        var drawing = new DrawingGroup { ClipGeometry = new RectangleGeometry(Bounds) };
        using DrawingContext context = drawing.Open();
        context.DrawRectangle(background is Color color ? new SolidColorBrush(color) : Brushes.Transparent, null, Bounds);
        foreach (PhotoLayer layer in _layers)
        {
            if (layer.Flipped)
            {
                context.PushTransform(new ScaleTransform(-1, 1, layer.AnchorX, 0));
            }

            context.DrawImage(layer.FrameAt(frame, fps), layer.Destination);
            if (layer.Flipped)
            {
                context.Pop();
            }
        }
        return drawing;
    }

    // Reuse the pixel surface while streaming frames to the encoder.
    internal sealed class Renderer
    {
        private readonly DrawingVisual _visual = new();
        private readonly RenderTargetBitmap _surface = new(Width, Height, 96, 96, PixelFormats.Pbgra32);

        internal BitmapSource Render(PhotoComposition composition, int frame = 0, int fps = 0, Color? background = null)
        {
            using (DrawingContext context = _visual.RenderOpen())
            {
                context.DrawDrawing(composition.Draw(frame, fps, background));
            }
            _surface.Clear();
            _surface.Render(_visual);
            return _surface;
        }
    }
}
