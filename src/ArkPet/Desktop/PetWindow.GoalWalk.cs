using System;
using System.Diagnostics;
using System.Windows;
using ArkPet.Windows.Media;
using Rectangle = System.Drawing.Rectangle;
using Screen = System.Windows.Forms.Screen;
using WindowBounds = ArkPet.Windows.Desktop.NativeMethods.WindowBounds;

namespace ArkPet.Windows.Desktop;

public partial class PetWindow
{
    private readonly PetMovement _movement;

    private WalkState CurrentWalkState => new(
        IsVisible && HasOutfit && !IsPinned && !IsStacked && !HasScreenEdgeActivity &&
        _scenario == DesktopScenario.Daily && (!Settings.PhysicsModeEnabled || _support is not null),
        WalkEnabled, _player.CanWalk, _player.HasManualLoop)
    {
        Pressed = _press is not null,
        Hovered = IsMouseOver,
        Speaking = _voice.IsPlaying,
        Reaction = _player.Reaction,
        MenuOpen = ContextMenu.IsOpen,
        AnimationsDisabled = !SystemParameters.ClientAreaAnimation
    };

    internal bool IsGoalWalking => _movement.Goal is not null;
    internal bool HasWalkAnimation => _player.CanWalk;

    internal Point? TreatDestination(int x, DesktopSurface support, Rectangle display)
    {
        if (HasDesktopActivity || !_movement.CanAcceptGoal(CurrentWalkState) || Screen.FromHandle(_handle).Bounds != display ||
            !NativeMethods.GetWindowRect(_handle, out WindowBounds bounds))
        {
            return null;
        }
        var feet = GetFeet(bounds);
        var artwork = GetArtworkRect(bounds);
        double y = support.Top - (artwork.Bottom - feet.Y);
        if (Settings.PhysicsModeEnabled)
        {
            if (!SameSurface(_support, support))
            {
                return null;
            }
            y = feet.Y;
        }
        return new Point(x, y);
    }

    internal void ReactToTreat()
    {
        if (_player.HasTouchAnimation)
        {
            _player.React();
        }
        else
        {
            ShowActivityBubble("♪", TimeSpan.FromSeconds(1.5));
        }
    }

    internal bool CanWalkTo(Point destination, WalkPurpose purpose = WalkPurpose.Automatic) =>
        _movement.CanWalkTo(CurrentWalkState, destination, purpose);

    private bool IsWithinReach(Point destination) =>
        NativeMethods.GetWindowRect(_handle, out WindowBounds bounds) &&
        IsGoalReachable(destination, bounds, _support, Stopwatch.GetTimestamp());

    internal bool TryWalkTo(object owner, Point destination, Action<WalkResult> onFinished,
        WalkPurpose purpose = WalkPurpose.Automatic)
    {
        if (!_movement.TryStartGoal(CurrentWalkState, owner, destination, _support, onFinished, purpose))
        {
            return false;
        }

        PauseRoaming();
        RefreshRoaming();
        if (_player.CanWalk)
        {
            _player.SetRoamingAction(RoamingAction.Walk);
        }
        return true;
    }

    internal void CancelGoalWalk(object? owner = null) => _movement.CancelGoal(owner);

    private bool UpdateGoalWalk(double elapsed, long now)
    {
        if (_movement.Goal is not { } goal)
        {
            return false;
        }

        switch (_movement.AdvanceGoal(CurrentWalkState))
        {
            case WalkDecision.Pause:
                return true;
            case WalkDecision.Cancel:
                _movement.CancelGoal();
                return true;
        }
        if (!NativeMethods.GetWindowRect(_handle, out WindowBounds bounds) ||
            !SameSurface(_support, goal.Support) || !IsGoalReachable(goal.Destination, bounds, goal.Support, now, checkPath: false))
        {
            _movement.FinishGoal(goal, WalkResult.Unreachable);
            return true;
        }

        var feet = GetFeet(bounds);
        double dx = goal.Destination.X - feet.X;
        double dy = Settings.PhysicsModeEnabled ? 0 : goal.Destination.Y - feet.Y;
        double distance = Math.Sqrt(dx * dx + dy * dy);
        double dpiScale = NativeMethods.GetDpiForWindow(_handle) / 96.0;
        if (distance < 1)
        {
            _movement.FinishGoal(goal, WalkResult.Arrived);
            return true;
        }

        FaceDirection(dx);
        if (!NativeMethods.GetWindowRect(_handle, out bounds))
        {
            _movement.FinishGoal(goal, WalkResult.Unreachable);
            return true;
        }
        double step = Math.Min(distance, elapsed * GetWalkingSpeed(dpiScale)) + goal.Remainder;
        if (step < 1)
        {
            goal.Remainder = step;
            return true;
        }

        double progress = Math.Min(1, step / distance);
        int deltaX = (int)Math.Round(dx * progress);
        int deltaY = (int)Math.Round(dy * progress);
        if (Settings.PhysicsModeEnabled && !HasSupportAt(feet.X + deltaX, goal.Support, now))
        {
            _movement.FinishGoal(goal, WalkResult.Unreachable);
            return true;
        }
        if (!NativeMethods.MoveWindow(_handle, bounds.Left + deltaX, bounds.Top + deltaY, deferErase: true))
        {
            _movement.FinishGoal(goal, WalkResult.Unreachable);
            return true;
        }

        goal.Remainder = step - Math.Sqrt(deltaX * deltaX + deltaY * deltaY);
        _atPrimaryCorner = false;
        if (progress == 1)
        {
            _movement.FinishGoal(goal, WalkResult.Arrived);
        }
        return true;
    }

    private bool IsGoalReachable(Point destination, WindowBounds bounds, DesktopSurface? support, long now, bool checkPath = true)
    {
        var area = GetActivityArea(out _);
        var feet = GetFeet(bounds);
        var artwork = GetArtworkRect(bounds);
        double dx = destination.X - feet.X;
        double dy = destination.Y - feet.Y;
        if (!double.IsFinite(dx) || !double.IsFinite(dy) || !ContainsFeet(area, feet, support) ||
            artwork.Left + dx < area.Left - 1 || artwork.Right + dx > area.Right + 1)
        {
            return false;
        }
        if (!Settings.PhysicsModeEnabled)
        {
            return artwork.Top + dy >= area.Top - 1 && artwork.Bottom + dy <= area.Bottom + 1;
        }

        double dpiScale = NativeMethods.GetDpiForWindow(_handle) / 96.0;
        if (support is null || Math.Abs(dy) > 8 * dpiScale || !HasSupportAt(destination.X, support, now))
        {
            return false;
        }
        if (checkPath)
        {
            int steps = (int)Math.Ceiling(Math.Abs(dx) / (8 * dpiScale));
            for (int index = 1; index < steps; index++)
            {
                if (!HasSupportAt(feet.X + dx * index / steps, support, now))
                {
                    return false;
                }
            }
        }
        return true;
    }

    private bool HasSupportAt(double x, DesktopSurface? support, long now)
    {
        if (support is not { } expected)
        {
            return false;
        }
        var display = Screen.FromHandle(_handle).Bounds;
        int column = (int)Math.Round(x);
        if (column < display.Left || column >= display.Right)
        {
            return false;
        }
        return SameSurface(DesktopSurface.FindSupport(display, column, expected.Top, expected.Top,
            display.Top, expected, now), expected);
    }

    private static bool SameSurface(DesktopSurface? left, DesktopSurface? right) =>
        left?.Handle == right?.Handle && left?.Kind == right?.Kind;

    private void RestAfterGoal()
    {
        PauseRoaming();
        if (!Settings.PhysicsModeEnabled && !CanChooseRoamingAction)
        {
            StopRoaming();
        }
    }
}
