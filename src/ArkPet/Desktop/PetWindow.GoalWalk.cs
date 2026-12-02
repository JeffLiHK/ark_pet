using System;
using System.Diagnostics;
using System.Windows;
using ArkPet.Windows.Media;
using Rectangle = System.Drawing.Rectangle;
using Screen = System.Windows.Forms.Screen;
using WindowBounds = ArkPet.Windows.Desktop.NativeMethods.WindowBounds;

namespace ArkPet.Windows.Desktop;

internal enum WalkResult { Arrived, Cancelled, Unreachable }

public partial class PetWindow
{
    private GoalWalk? _goalWalk;

    internal bool HasWalkAnimation => _player.CanWalk;

    internal Point? TreatDestination(int x, DesktopSurface support, Rectangle display)
    {
        if (HasDesktopActivity || !CanAcceptWalkGoal() || Screen.FromHandle(_handle).Bounds != display ||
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

    internal bool CanAcceptWalkGoal(bool allowStationary = false) =>
        _press is null && !_player.IsPlayingReactionClip && CanContinueWalkGoal(allowStationary);

    private bool CanContinueWalkGoal(bool allowStationary) =>
        IsVisible && HasOutfit && !IsPinned && !IsStacked && !HasScreenEdgeActivity &&
        _scenario == DesktopScenario.Daily && SystemParameters.ClientAreaAnimation &&
        (allowStationary || WalkEnabled && _player.CanWalk) &&
        !ContextMenu.IsOpen &&
        (!Settings.PhysicsModeEnabled || _support is not null);

    internal bool CanWalkTo(Point destination, bool allowStationary = false) =>
        CanAcceptWalkGoal(allowStationary) && NativeMethods.GetWindowRect(_handle, out WindowBounds bounds) &&
        IsGoalReachable(destination, bounds, _support, Stopwatch.GetTimestamp());

    internal bool TryWalkTo(object owner, Point destination, Action<WalkResult> onFinished, bool allowStationary = false)
    {
        if (_goalWalk is not null || (_desktopActivity is { } activity && !Equals(activity, owner)) ||
            !CanWalkTo(destination, allowStationary))
        {
            return false;
        }

        PauseRoaming();
        _goalWalk = new GoalWalk(owner, destination, _support, onFinished, allowStationary);
        RefreshRoaming();
        if (_player.CanWalk)
        {
            _player.SetRoamingAction(RoamingAction.Walk);
        }
        return true;
    }

    internal void CancelGoalWalk(object? owner = null)
    {
        if (_goalWalk is { } goal && (owner is null || Equals(goal.Owner, owner)))
        {
            FinishGoalWalk(goal, WalkResult.Cancelled);
        }
    }

    private bool UpdateGoalWalk(double elapsed, long now)
    {
        if (_goalWalk is not { } goal)
        {
            return false;
        }

        if (_press is not null)
        {
            return true;
        }
        if (!CanContinueWalkGoal(goal.AllowStationary))
        {
            FinishGoalWalk(goal, WalkResult.Cancelled);
            return true;
        }
        if (!NativeMethods.GetWindowRect(_handle, out WindowBounds bounds) ||
            !SameSurface(_support, goal.Support) || !IsGoalReachable(goal.Destination, bounds, goal.Support, now, checkPath: false))
        {
            FinishGoalWalk(goal, WalkResult.Unreachable);
            return true;
        }

        var feet = GetFeet(bounds);
        double dx = goal.Destination.X - feet.X;
        double dy = Settings.PhysicsModeEnabled ? 0 : goal.Destination.Y - feet.Y;
        double distance = Math.Sqrt(dx * dx + dy * dy);
        double dpiScale = NativeMethods.GetDpiForWindow(_handle) / 96.0;
        if (distance < 1)
        {
            FinishGoalWalk(goal, WalkResult.Arrived);
            return true;
        }

        FaceDirection(dx);
        if (!NativeMethods.GetWindowRect(_handle, out bounds))
        {
            FinishGoalWalk(goal, WalkResult.Unreachable);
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
            FinishGoalWalk(goal, WalkResult.Unreachable);
            return true;
        }
        if (!NativeMethods.MoveWindow(_handle, bounds.Left + deltaX, bounds.Top + deltaY, deferErase: true))
        {
            FinishGoalWalk(goal, WalkResult.Unreachable);
            return true;
        }

        goal.Remainder = step - Math.Sqrt(deltaX * deltaX + deltaY * deltaY);
        _atPrimaryCorner = false;
        if (progress == 1)
        {
            FinishGoalWalk(goal, WalkResult.Arrived);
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
        // A grounded window is positioned in whole pixels, but its artwork can end on a fractional pixel.
        var feetForArea = support is { } surface && Math.Abs(feet.Y - surface.Top) <= 0.5
            ? feet with { Y = surface.Top } : feet;
        if (!double.IsFinite(dx) || !double.IsFinite(dy) || !ContainsFeet(area, feetForArea) ||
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

    private void FinishGoalWalk(GoalWalk goal, WalkResult result)
    {
        _goalWalk = null;
        PauseRoaming();
        if (!Settings.PhysicsModeEnabled && !CanChooseRoamingAction)
        {
            StopRoaming();
        }
        goal.OnFinished(result);
    }

    private sealed record GoalWalk(object Owner, Point Destination, DesktopSurface? Support, Action<WalkResult> OnFinished,
        bool AllowStationary)
    {
        internal double Remainder { get; set; }
    }
}
