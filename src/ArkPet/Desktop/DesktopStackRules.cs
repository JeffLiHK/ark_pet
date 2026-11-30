using System;

namespace ArkPet.Windows.Desktop;

internal static class DesktopStackRules
{
    internal const int MaximumPets = 4;

    internal static bool IsGentleLanding(double fromY, double toY, double speedDip) =>
        speedDip is >= 0 and <= 360 && toY >= fromY;

    internal static bool CrossesSeat(double fromY, double toY, double seatY, double x, double seatX,
        double halfWidth, double minimumY, double otherSurfaceY) =>
        seatY >= minimumY && seatY >= fromY - 1 && seatY <= toY && seatY < otherSurfaceY &&
        Math.Abs(x - seatX) <= halfWidth;
}
