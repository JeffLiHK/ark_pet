using System;
using System.Windows;
using PixelPoint = System.Drawing.Point;
using Screen = System.Windows.Forms.Screen;
using Bounds = ArkPet.Windows.Desktop.NativeMethods.WindowBounds;

namespace ArkPet.Windows.Desktop;

public partial class PetWindow
{
    private PetWindow? _stackBelow;
    private PetWindow? _stackAbove;
    private DesktopPosition? _beforeStack;
    internal bool IsStacked => _stackBelow is not null || _stackAbove is not null;

    private bool CanStack => IsVisible && HasOutfit && Settings.PhysicsModeEnabled &&
        _scenario == DesktopScenario.Daily && !IsPinned && !HasScreenEdgeActivity &&
        !_movement.IsDragging && _throwDisplay is null && !HasDesktopActivity;

    private bool TryPlaceOnPet(double releaseSpeed)
    {
        if (!CanStack || releaseSpeed > DesktopStackRules.MaximumLandingSpeedDip ||
            !NativeMethods.GetWindowRect(_handle, out Bounds bounds))
        {
            return false;
        }

        var feet = GetFeet(bounds);
        var display = Screen.FromPoint(PixelPoint.Round(feet)).Bounds;
        double tolerance = DesktopStackRules.PlacementToleranceDip * NativeMethods.GetDpiForWindow(_handle) / 96.0;
        return TryLandOnPet(display, feet.X, feet.Y - tolerance, feet.Y + tolerance, placementY: feet.Y);
    }

    private bool TryLandOnPet(System.Drawing.Rectangle display, double x, double minimumY, double maximumY,
        DesktopSurface? surface = null, double? placementY = null)
    {
        if (!CanStack || _press is not null || _support is not null || IsStacked ||
            Application.Current is not App app)
        {
            return false;
        }

        PetWindow? best = null;
        double surfaceY = surface?.Top ?? double.PositiveInfinity;
        double bestScore = double.PositiveInfinity;
        foreach (var entry in app.Pets)
        {
            PetWindow candidate = entry.Window;
            if (candidate == this || !candidate.CanStack || candidate._press is not null || candidate._stackAbove is not null ||
                !candidate.TryGetStackSeat(out Point seat, out double halfWidth) ||
                seat.Y >= surfaceY || !display.Contains((int)Math.Floor(seat.X), (int)Math.Floor(seat.Y)) ||
                !DesktopStackRules.ReachesSeat(minimumY, maximumY, seat.Y, x, seat.X, halfWidth))
            {
                continue;
            }

            // A hand placement targets the nearest head. Gravity takes the first surface crossed.
            double score = placementY is { } y ? new Vector(x - seat.X, y - seat.Y).LengthSquared : seat.Y;
            if (score >= bestScore || !candidate.HasStackSupportBelow() || !StackFitsAt(seat))
            {
                continue;
            }
            best = candidate;
            bestScore = score;
        }

        if (best is null)
        {
            return false;
        }

        _beforeStack = CaptureDesktopPosition();
        CancelGoalWalk();
        PauseRoaming();
        ResetPhysicsPosition();
        _stackBelow = best;
        best._stackAbove = this;
        return FollowStackSupport();
    }

    private bool HasStackSupportBelow()
    {
        PetWindow root = this;
        while (root._stackBelow is { } below)
        {
            if (!below.CanStack)
            {
                return false;
            }
            root = below;
        }
        return root._support is not null;
    }

    private bool TryGetStackSeat(out Point seat, out double halfWidth)
    {
        seat = default;
        halfWidth = 0;
        if (!NativeMethods.GetWindowRect(_handle, out Bounds bounds))
        {
            return false;
        }
        Rect art = GetArtworkRect(bounds);
        seat = new Point(art.Left + art.Width / 2, art.Top + art.Height * 0.08);
        halfWidth = art.Width * 0.22;
        return true;
    }

    private bool StackFitsAt(Point seat)
    {
        if (!NativeMethods.GetWindowRect(_handle, out Bounds bounds))
        {
            return false;
        }
        var area = GetActivityArea(out _);
        var art = GetArtworkRect(bounds);
        double currentBottom = art.Bottom;
        double currentCenter = GetFeet(bounds).X;
        double x = seat.X - currentCenter;
        double y = seat.Y - currentBottom;
        return art.Left + x >= area.Left - 1 && art.Right + x <= area.Right + 1 &&
            art.Top + y >= area.Top - 1 && art.Bottom + y <= area.Bottom + 1;
    }

    private bool FollowStackSupport()
    {
        if (_stackBelow is not { } below)
        {
            return false;
        }
        if (!CanStack || !below.CanStack || !below.TryGetStackSeat(out Point seat, out _) ||
            !StackFitsAt(seat) || !NativeMethods.GetWindowRect(_handle, out Bounds bounds))
        {
            BreakStack();
            return false;
        }
        int left = bounds.Left + (int)Math.Round(seat.X - GetFeet(bounds).X);
        int top = bounds.Top + (int)Math.Round(seat.Y - GetArtworkRect(bounds).Bottom);
        if ((left != bounds.Left || top != bounds.Top) &&
            !NativeMethods.MoveWindow(_handle, left, top, deferErase: true))
        {
            BreakStack();
            return false;
        }
        _atPrimaryCorner = false;
        _player.SetRoamingAction(Media.RoamingAction.Idle);
        return true;
    }

    private void UpdateStackAbove()
    {
        if (_stackAbove is { } above)
        {
            if (CanStack && _support is not null && _throwDisplay is null)
            {
                for (PetWindow? pet = above; pet is not null && pet.FollowStackSupport(); pet = pet._stackAbove)
                {
                }
            }
            else
            {
                above.BreakStack();
            }
        }
    }

    private void BreakStack()
    {
        for (PetWindow? pet = this; pet is not null;)
        {
            PetWindow? above = pet._stackAbove;
            if (pet._stackBelow is { } below)
            {
                below._stackAbove = null;
                pet._stackBelow = null;
                pet._beforeStack = null;
                pet.ResetPhysicsPosition();
            }
            pet = above;
        }
    }
}
