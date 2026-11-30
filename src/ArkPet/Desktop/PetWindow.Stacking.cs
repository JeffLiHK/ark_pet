using System;
using System.Windows;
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
        !_dragging && _throwDisplay is null && !HasDesktopActivity;

    private bool TryLandOnPet(System.Drawing.Rectangle display, int x, double fromY, double toY,
        double minimumY, double speed, DesktopSurface? surface)
    {
        if (!CanStack || _press is not null || _support is not null || IsStacked ||
            !DesktopStackRules.IsGentleLanding(fromY, toY, speed) ||
            Application.Current is not App app)
        {
            return false;
        }

        PetWindow? best = null;
        double bestY = surface?.Top ?? double.PositiveInfinity;
        foreach (var entry in app.Pets)
        {
            PetWindow candidate = entry.Window;
            if (candidate == this || !candidate.CanStack || candidate._press is not null || candidate._stackAbove is not null ||
                !candidate.HasStackSupportBelow() || Screen.FromHandle(candidate._handle).Bounds != display ||
                !candidate.TryGetStackSeat(out Point seat, out double halfWidth) ||
                !DesktopStackRules.CrossesSeat(fromY, toY, seat.Y, x, seat.X, halfWidth, minimumY, bestY) ||
                !StackFitsAt(seat))
            {
                continue;
            }
            best = candidate;
            bestY = seat.Y;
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
        int depth = 1;
        PetWindow root = this;
        while (root._stackBelow is { } below)
        {
            if (++depth >= DesktopStackRules.MaximumPets || !below.CanStack)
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
        _stackAbove?.BreakStack();
        if (_stackBelow is { } below)
        {
            below._stackAbove = null;
            _stackBelow = null;
            _beforeStack = null;
            ResetPhysicsPosition();
        }
    }
}
