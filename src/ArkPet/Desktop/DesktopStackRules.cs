using System;

namespace ArkPet.Windows.Desktop;

internal static class DesktopStackRules
{
    internal const double PlacementToleranceDip = 16;
    internal const double MaximumLandingSpeedDip = 360;

    internal static bool IsGentleLanding(double fromY, double toY, double speedDip) =>
        speedDip is >= 0 and <= MaximumLandingSpeedDip && toY >= fromY;

    internal static bool ReachesSeat(double minimumY, double maximumY, double seatY, double x, double seatX,
        double halfWidth) =>
        seatY >= minimumY && seatY <= maximumY &&
        Math.Abs(x - seatX) <= halfWidth;
}
