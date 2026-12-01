using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using Rect = System.Windows.Rect;

namespace ArkPet.Windows.Desktop;

internal static class ScreenEdgeGeometry
{
    internal static int? FindAdjacentDisplay(Rectangle source, IReadOnlyList<Rectangle> displays, int direction, double y)
    {
        return Enumerable.Range(0, displays.Count)
            .Where(index => IsAdjacent(source, displays[index], direction))
            .OrderBy(index =>
            {
                Rectangle display = displays[index];
                double top = Math.Max(source.Top, display.Top);
                double bottom = Math.Min(source.Bottom, display.Bottom);
                return Math.Abs(y - Math.Clamp(y, top, bottom));
            })
            .ThenBy(index => displays[index].Top)
            .ThenBy(index => displays[index].Left)
            .Select(index => (int?)index)
            .FirstOrDefault();
    }

    internal static bool IsAdjacent(Rectangle source, Rectangle destination, int direction) =>
        (direction < 0 ? destination.Right == source.Left : destination.Left == source.Right) &&
        Math.Max(source.Top, destination.Top) < Math.Min(source.Bottom, destination.Bottom);

    internal static double MapHeight(double y, Rectangle sourceWork, Rectangle destinationWork) =>
        destinationWork.Top + Math.Clamp((y - sourceWork.Top) / Math.Max(1, sourceWork.Height), 0, 1) * destinationWork.Height;

    internal static double PeekLeft(int edge, int visibleSide, double artworkWidth, double reveal) =>
        visibleSide < 0 ? edge - artworkWidth * reveal : edge - artworkWidth * (1 - reveal);

    internal static Rect PlacePortal(Rect artwork, Rectangle viewport)
    {
        double size = Math.Min(Math.Max(artwork.Height * 1.25, artwork.Width * 1.15),
            Math.Min(viewport.Width, viewport.Height));
        if (size <= 0)
        {
            return Rect.Empty;
        }

        double left = Math.Clamp(artwork.Left + (artwork.Width - size) / 2, viewport.Left, viewport.Right - size);
        double top = Math.Clamp(artwork.Bottom - size * 0.87, viewport.Top, viewport.Bottom - size);
        return new Rect(left, top, size, size);
    }
}
