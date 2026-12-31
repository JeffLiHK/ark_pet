using System;
using System.Buffers;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace ArkPet.Windows.Desktop;

internal static class ArtworkBounds
{
    internal static (Rect Bounds, Vector PreviewOffset) MeasureFrame(BitmapSource frame) =>
        WithPixels(frame, MeasureVisibleFrame);

    private static (Rect Bounds, Vector PreviewOffset) MeasureVisibleFrame(BitmapSource frame, byte[] data)
    {
        Int32Rect pixels = VisiblePixels(data, frame.PixelWidth, frame.PixelHeight, minimumAlpha: 1, out double centerX);
        if (pixels.IsEmpty)
        {
            return (Rect.Empty, default);
        }

        Rect area = FrameArea(frame);
        var bounds = new Rect(area.X + pixels.X * area.Width / frame.PixelWidth,
            area.Y + pixels.Y * area.Height / frame.PixelHeight,
            pixels.Width * area.Width / frame.PixelWidth, pixels.Height * area.Height / frame.PixelHeight);
        // Thin details like tails contribute less to horizontal placement than the body.
        double previewX = area.X + centerX * area.Width / frame.PixelWidth;
        return (bounds, new Vector(0.5 - previewX, 0.5 - (bounds.Y + bounds.Height / 2)));
    }

    internal static Rect FrameArea(BitmapSource frame)
    {
        // Stretch="Uniform" centers the bitmap in the square artwork canvas.
        double size = Math.Max(frame.Width, frame.Height);
        double width = frame.Width / size;
        double height = frame.Height / size;
        return new Rect((1 - width) / 2, (1 - height) / 2, width, height);
    }

    internal static Point? HeadTop(BitmapSource frame) => WithPixels<Point?>(frame, FindHeadTop);

    private static Point? FindHeadTop(BitmapSource frame, byte[] pixels)
    {
        const byte minimumAlpha = 48;
        int width = frame.PixelWidth;
        Int32Rect body = VisiblePixels(pixels, width, frame.PixelHeight, minimumAlpha, out _);
        if (body.IsEmpty)
        {
            return null;
        }

        // The densest part of the upper silhouette usually contains the head.
        // Weight nearby columns so a wing or raised tail farther away has less influence.
        int bandTop = body.Y + body.Height / 10;
        int bandBottom = body.Y + Math.Max(body.Height / 3, body.Height / 10 + 1);
        var columns = new int[body.Width];
        for (int y = bandTop; y < bandBottom; y++)
        {
            for (int column = 0; column < columns.Length; column++)
            {
                byte alpha = pixels[(y * width + body.X + column) * 4 + 3];
                if (alpha >= minimumAlpha)
                {
                    columns[column] += alpha;
                }
            }
        }

        int radius = Math.Max(2, body.Height / 5);
        int bestScore = 0;
        int firstBest = 0;
        int lastBest = columns.Length - 1;
        for (int column = 0; column < columns.Length; column++)
        {
            int score = 0;
            for (int nearby = Math.Max(0, column - radius); nearby <= Math.Min(columns.Length - 1, column + radius); nearby++)
            {
                score += columns[nearby] * (radius + 1 - Math.Abs(nearby - column));
            }
            if (score > bestScore)
            {
                bestScore = score;
                firstBest = column;
            }
            if (score == bestScore)
            {
                lastBest = column;
            }
        }

        double center = body.X + (firstBest + lastBest + 1) / 2.0;
        Rect area = FrameArea(frame);
        return new Point(area.X + center * area.Width / width, area.Y + body.Y * area.Height / frame.PixelHeight);
    }

    internal static Int32Rect VisiblePixels(BitmapSource frame) =>
        WithPixels(frame, static (source, pixels) =>
            VisiblePixels(pixels, source.PixelWidth, source.PixelHeight, minimumAlpha: 1, out _));

    private static TResult WithPixels<TResult>(BitmapSource frame, Func<BitmapSource, byte[], TResult> measure)
    {
        BitmapSource bitmap = frame.Format == PixelFormats.Bgra32 || frame.Format == PixelFormats.Pbgra32
            ? frame
            : new FormatConvertedBitmap(frame, PixelFormats.Bgra32, null, 0);
        int stride = checked(bitmap.PixelWidth * 4);
        byte[] pixels = ArrayPool<byte>.Shared.Rent(checked(stride * bitmap.PixelHeight));
        try
        {
            bitmap.CopyPixels(pixels, stride, 0);
            return measure(frame, pixels);
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(pixels);
        }
    }

    private static Int32Rect VisiblePixels(byte[] pixels, int width, int height, byte minimumAlpha, out double centerX)
    {
        int stride = width * 4;
        int left = width;
        int top = height;
        int right = 0;
        int bottom = 0;
        long alphaSum = 0;
        long weightedX = 0;
        for (int y = 0; y < height; y++)
        {
            for (int x = 0; x < width; x++)
            {
                byte alpha = pixels[y * stride + x * 4 + 3];
                if (alpha >= minimumAlpha)
                {
                    left = Math.Min(left, x);
                    top = Math.Min(top, y);
                    right = Math.Max(right, x + 1);
                    bottom = Math.Max(bottom, y + 1);
                    alphaSum += alpha;
                    weightedX += (long)x * alpha;
                }
            }
        }

        centerX = alphaSum == 0 ? 0 : (double)weightedX / alphaSum + 0.5;
        return right == 0 ? Int32Rect.Empty : new Int32Rect(left, top, right - left, bottom - top);
    }
}
