using System;
using System.Drawing;
using Rect = System.Windows.Rect;

namespace ArkPet.Windows.Desktop;

internal static class PetPlacement
{
    private const double DefaultSizeDip = 160;
    private const double DefaultRestingHeightDip = 90;
    private const double MaxArtworkScale = 1.5;

    internal static double BaseSizeDip(int sizePercent) => DefaultSizeDip * sizePercent / PetSettings.DefaultSize;

    // Limit canvas growth for sparse assets and fit wide idle poses within one placement slot.
    internal static double ArtworkScale(Rect artwork) => artwork.IsEmpty ? 1 : Math.Min(MaxArtworkScale,
        Math.Min(DefaultRestingHeightDip / (DefaultSizeDip * artwork.Height), 1 / artwork.Width));

    // A grounded pet's feet may round to the first pixel of the monitor below it.
    // Use a point inside the sprite for display lookup, without changing the saved anchor.
    internal static Point DisplayPoint(PointF feet, Rect artwork) => new(
        InsidePixel(feet.X, artwork.Left, artwork.Right),
        InsidePixel(feet.Y, artwork.Top, artwork.Bottom));

    private static int InsidePixel(float anchor, double start, double end)
    {
        int first = (int)Math.Round(start);
        return Math.Clamp((int)Math.Round(anchor), first, Math.Max(first, (int)Math.Round(end) - 1));
    }

    internal static Point FitToArea(Rectangle area, Rect artwork, PointF feet, double x, double y) => new(
        FitAxis(area.Left, area.Right, artwork.Left, artwork.Right, feet.X, x),
        FitAxis(area.Top, area.Bottom, artwork.Top, artwork.Bottom, feet.Y, y));

    private static int FitAxis(int start, int end, double near, double far, double anchor, double target)
    {
        // Only the window moves in whole pixels. Round the limits inward so neither edge is clipped.
        double minimum = Math.Ceiling(start - Math.Min(near, anchor));
        double maximum = Math.Floor(end - Math.Max(far, anchor));
        if (minimum <= maximum)
        {
            return (int)Math.Clamp(Math.Round(target - anchor), minimum, maximum);
        }

        // An oversized sprite cannot fit. Center it as far as its feet can stay inside the area.
        double centered = Math.Round((start + (double)end - near - far) / 2);
        double first = Math.Ceiling(start - anchor);
        return (int)Math.Clamp(centered, first, Math.Max(first, Math.Floor(end - anchor)));
    }
}
