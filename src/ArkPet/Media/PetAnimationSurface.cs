using System;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace ArkPet.Windows.Media;

public sealed class PetAnimationSurface : FrameworkElement
{
    private readonly DrawingVisual _drawing = new();
    private bool _live;
    private Vector _centerOffset;

    public PetAnimationSurface()
    {
        RenderOptions.SetBitmapScalingMode(_drawing, BitmapScalingMode.HighQuality);
        AddVisualChild(_drawing);
    }

    internal BitmapSource? Frame { get; private set; }

    protected override int VisualChildrenCount => 1;

    protected override Visual GetVisualChild(int index) =>
        index == 0 ? _drawing : throw new ArgumentOutOfRangeException(nameof(index));

    protected override Size ArrangeOverride(Size finalSize)
    {
        DrawFrame(finalSize);
        return finalSize;
    }

    internal void ShowFrame(BitmapSource? frame, bool live = false, Vector centerOffset = default)
    {
        if (ReferenceEquals(Frame, frame) && _live == live && _centerOffset == centerOffset)
        {
            return;
        }

        Frame = frame;
        _centerOffset = centerOffset;
        if (_live != live)
        {
            _live = live;
            // Live frames already match the monitor's pixel density and only need a small resample.
            RenderOptions.SetBitmapScalingMode(_drawing, live ? BitmapScalingMode.Linear : BitmapScalingMode.HighQuality);
        }
        DrawFrame(RenderSize);
    }

    private void DrawFrame(Size size)
    {
        // Redraw the visual without invalidating the layout of the window on every pose.
        using DrawingContext context = _drawing.RenderOpen();
        if (Frame is { } frame && size.Width > 0 && size.Height > 0)
        {
            double scale = Math.Min(size.Width / frame.Width, size.Height / frame.Height);
            double width = frame.Width * scale;
            double height = frame.Height * scale;
            double canvasSize = Math.Max(width, height);
            context.DrawImage(frame, new Rect((size.Width - width) / 2 + _centerOffset.X * canvasSize,
                (size.Height - height) / 2 + _centerOffset.Y * canvasSize, width, height));
        }
    }
}
