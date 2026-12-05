using System;
using System.Windows;
using ArkPet.Windows.Media;
using Screen = System.Windows.Forms.Screen;
using Bounds = ArkPet.Windows.Desktop.NativeMethods.WindowBounds;

namespace ArkPet.Windows.Desktop;

internal enum DesktopActivity { Furniture, Chase, Race }

public partial class PetWindow
{
    private DesktopActivity? _desktopActivity;
    private DesktopPosition? _beforeRace;
    private DesktopPosition? _beforeChase;
    private DesktopPosition? _beforeFurnitureSeat;
    private int _furnitureSeatOffset;
    private bool _beforeRaceFlipped;
    private RaceMotion _raceMotion;

    internal bool HasDesktopActivity => _desktopActivity.HasValue;
    internal bool IsChasePaused => _press is not null || _player.IsPlayingReactionClip;
    internal bool HasFurnitureSitAnimation => _player.CanSit;
    internal bool HasFurnitureSleepAnimation => _player.CanSleep || _player.CanSit;
    internal bool IsWalkingFreely => _walk is not null && WalkEnabled;
    internal bool HasPendingRacePress => OwnsActivity(DesktopActivity.Race) && _press is not null && !_dragging;
    internal bool IsOnDisplay(System.Drawing.Rectangle display) => Screen.FromHandle(_handle).Bounds == display;
    internal bool LayoutFlipped => _beforeRace is not null ? _beforeRaceFlipped : IsFlipped;
    internal bool CanRace => _player.CanWalk && SystemParameters.ClientAreaAnimation &&
        IsVisible && HasOutfit && !IsPinned && !IsStacked && !HasScreenEdgeActivity &&
        _scenario == DesktopScenario.Daily && !_automaticPassThrough && _press is null &&
        !ContextMenu.IsOpen && _throwDisplay is null && (OwnsActivity(DesktopActivity.Race) ||
            (!_player.IsReacting && !_voice.IsPlaying && (!Settings.PhysicsModeEnabled || _support is not null)));

    internal bool OwnsActivity(DesktopActivity activity) => _desktopActivity == activity;

    internal bool BeginDesktopActivity(DesktopActivity activity, bool allowStationary = false)
    {
        if (HasDesktopActivity ||
            (activity == DesktopActivity.Race ? !CanRace :
                !CanAcceptWalkGoal(allowStationary, allowManualAction: activity == DesktopActivity.Chase || allowStationary) ||
                _automaticPassThrough || _throwDisplay is not null))
        {
            return false;
        }

        EndAutoYield(restore: true);
        CancelGoalWalk();
        WakeIdleCompanion();
        PauseRoaming();
        if (activity == DesktopActivity.Race)
        {
            _beforeRace = CaptureDesktopPosition();
            if (_beforeRace is null)
            {
                return false;
            }
            _beforeRaceFlipped = IsFlipped;
            ResetPhysicsPosition();
            _player.SetMovementModes(freeMode: true, Settings.PhysicsModeEnabled);
        }
        else if (activity == DesktopActivity.Chase)
        {
            _beforeChase = CaptureDesktopPosition();
        }
        _desktopActivity = activity;
        _player.SuspendManualAction(true);
        ManualActionChanged?.Invoke(this, EventArgs.Empty);
        return true;
    }

    internal void EndDesktopActivity(DesktopActivity? activity = null, bool restore = true)
    {
        if (_desktopActivity is not { } current || (activity.HasValue && activity != current))
        {
            return;
        }
        _desktopActivity = null;
        _beforeChase = null;
        _beforeFurnitureSeat = null;
        CancelGoalWalk();
        if (_furnitureSeatOffset != 0)
        {
            if (restore && NativeMethods.GetWindowRect(_handle, out Bounds bounds))
            {
                NativeMethods.MoveWindow(_handle, bounds.Left, bounds.Top + _furnitureSeatOffset, deferErase: true);
            }
            _furnitureSeatOffset = 0;
            ResetPhysicsPosition();
        }
        if (_beforeRace is { } saved)
        {
            _beforeRace = null;
            _raceMotion = RaceMotion.Idle;
            _player.CancelReaction();
            _player.SetMovementModes(WalkEnabled, Settings.PhysicsModeEnabled);
            if (restore)
            {
                SetFlipped(_beforeRaceFlipped);
                RestoreDesktopPosition(saved);
            }
        }
        PauseRoaming();
        _player.SuspendManualAction(false);
        ManualActionChanged?.Invoke(this, EventArgs.Empty);
    }

    internal Point? ChaseTarget(Point cursor, Point feet, double distance, Point? previousTarget)
    {
        if (_desktopActivity != DesktopActivity.Chase ||
            !Screen.FromHandle(_handle).Bounds.Contains((int)cursor.X, (int)cursor.Y) ||
            !NativeMethods.GetWindowRect(_handle, out Bounds bounds))
        {
            return null;
        }

        var area = GetActivityArea(out _);
        var artwork = GetArtworkRect(bounds);
        double left = area.Left + feet.X - artwork.Left;
        double right = area.Right + feet.X - artwork.Right;
        if (left > right)
        {
            return null;
        }

        double y = feet.Y;
        if (!Settings.PhysicsModeEnabled)
        {
            double top = area.Top + feet.Y - artwork.Top;
            double bottom = area.Bottom + feet.Y - artwork.Bottom;
            if (top > bottom)
            {
                return null;
            }
            y = Math.Clamp(cursor.Y, top, bottom);
        }
        double offset = feet.X <= cursor.X ? -distance : distance;
        Point near = new(cursor.X + offset, y);
        Point far = new(cursor.X - offset, y);
        if (near.X >= left && near.X <= right && CanWalkTo(near))
        {
            return near;
        }
        if (far.X >= left && far.X <= right && CanWalkTo(far))
        {
            return far;
        }

        // Try both sides before using the edge of a confined activity area.
        Point nearEdge = new(Math.Clamp(near.X, left, right), y);
        Point farEdge = new(Math.Clamp(far.X, left, right), y);
        if (nearEdge != near && CanWalkTo(nearEdge))
        {
            return nearEdge;
        }
        if (farEdge != far && CanWalkTo(farEdge))
        {
            return farEdge;
        }

        // A window may support a closer position even when neither spaced position is reachable.
        double closeOffset = Math.CopySign(Math.Min(distance, 40 * DesktopDpiScale), offset);
        Point first = new(Math.Clamp(cursor.X + closeOffset, left, right), y);
        Point second = new(Math.Clamp(cursor.X - closeOffset, left, right), y);
        if (previousTarget is { } previous && Math.Abs(first.X - previous.X) < Math.Abs(second.X - previous.X))
        {
            (first, second) = (second, first);
        }
        Point aligned = new(Math.Clamp(cursor.X, left, right), y);
        return CanWalkTo(first) ? first : CanWalkTo(second) ? second :
            CanWalkTo(aligned) ? aligned : null;
    }

    internal bool IsNearFurniture(System.Drawing.Point basePoint, System.Drawing.Rectangle display) =>
        DesktopFeet is { } feet && IsOnDisplay(display) &&
        Math.Abs(feet.X - basePoint.X) <= 150 * DesktopDpiScale &&
        Math.Abs(feet.Y - basePoint.Y) <= 80 * DesktopDpiScale;

    internal Point? FurnitureTarget(System.Drawing.Point basePoint, System.Drawing.Rectangle display, Point feet,
        double? seatHeightDip, bool allowStationary)
    {
        if (IsStacked || Screen.FromHandle(_handle).Bounds != display ||
            Math.Abs(feet.X - basePoint.X) > 150 * DesktopDpiScale ||
            !NativeMethods.GetWindowRect(_handle, out Bounds bounds))
        {
            return null;
        }
        if (Settings.PhysicsModeEnabled &&
            (_support is not { } support || Math.Abs(support.Top - basePoint.Y) > 8 * DesktopDpiScale))
        {
            return null;
        }
        var artwork = GetArtworkRect(bounds);
        if (seatHeightDip is { } height && artwork.Top + basePoint.Y - height * DesktopDpiScale - feet.Y <
            GetActivityArea(out _).Top)
        {
            return null;
        }

        double y = Settings.PhysicsModeEnabled ? feet.Y : basePoint.Y - (artwork.Bottom - feet.Y);
        var target = new Point(basePoint.X, y);
        return Math.Abs(feet.Y - y) <= 72 * DesktopDpiScale &&
            CanWalkTo(target, allowStationary, allowManualAction: allowStationary) ? target : null;
    }

    internal bool CanContinueDesktopWalk(DesktopActivity activity, bool allowStationary = false) => _desktopActivity == activity &&
        (allowStationary || WalkEnabled) && IsVisible && !IsPinned && !IsStacked && !HasScreenEdgeActivity &&
        _scenario == DesktopScenario.Daily && !_automaticPassThrough && SystemParameters.ClientAreaAnimation && _press is null &&
        !ContextMenu.IsOpen && (!Settings.PhysicsModeEnabled || _support is not null &&
            (_furnitureSeatOffset == 0 || DesktopFeet is { } feet &&
                HasSupportAt(feet.X, _support, System.Diagnostics.Stopwatch.GetTimestamp())));

    internal void WatchChaseTarget(Point cursor, bool react)
    {
        if (DesktopFeet is { } feet)
        {
            FaceDirection(cursor.X - feet.X);
        }
        _player.SetRoamingAction(RoamingAction.Idle);
        if (react && !_player.IsReacting)
        {
            ReactToTreat();
        }
    }

    internal bool TryRestAtFurniture(RoamingAction action, double restHeightDip, int baseY)
    {
        RoamingAction resolved;
        if (action == RoamingAction.Sleep)
        {
            if (_player.CanSleep)
            {
                resolved = RoamingAction.Sleep;
            }
            else if (_player.CanSit)
            {
                resolved = RoamingAction.Sit;
            }
            else
            {
                return false;
            }
        }
        else if (action == RoamingAction.Sit && _player.CanSit)
        {
            resolved = RoamingAction.Sit;
        }
        else
        {
            return false;
        }

        if (!NativeMethods.GetWindowRect(_handle, out Bounds bounds))
        {
            return false;
        }

        double seatY = baseY - restHeightDip * DesktopDpiScale;
        int offset = (int)Math.Round(GetFeet(bounds).Y - seatY);
        var area = GetActivityArea(out _);
        var beforeSeat = CaptureDesktopPosition();
        if (GetArtworkRect(bounds).Top - offset < area.Top ||
            !NativeMethods.MoveWindow(_handle, bounds.Left, bounds.Top - offset, deferErase: true))
        {
            return false;
        }

        _beforeFurnitureSeat = beforeSeat;
        _furnitureSeatOffset = offset;
        _player.SetRoamingAction(resolved);
        return true;
    }

    internal double DesktopArtworkHeight => NativeMethods.GetWindowRect(_handle, out Bounds bounds)
        ? GetArtworkRect(bounds).Height : 90 * DesktopDpiScale;

    internal bool CanRaceOn(string display) => CanRace &&
        (Activity.Scope == ActivityScope.CurrentDisplay ||
         Activity.Scope == ActivityScope.SelectedDisplay && Activity.Display == display);

    internal bool SetRacePosition(Point target, RaceMotion motion)
    {
        if (!OwnsActivity(DesktopActivity.Race) || !CanRace ||
            !NativeMethods.GetWindowRect(_handle, out Bounds bounds))
        {
            return false;
        }
        FaceDirection(1);
        for (int attempt = 0; attempt < 2; attempt++)
        {
            if (!NativeMethods.GetWindowRect(_handle, out bounds))
            {
                return false;
            }
            var feet = GetFeet(bounds);
            int left = bounds.Left + (int)Math.Round(target.X - feet.X);
            int top = bounds.Top + (int)Math.Round(target.Y - feet.Y);
            if (left == bounds.Left && top == bounds.Top)
            {
                break;
            }
            uint dpiBeforeMove = NativeMethods.GetDpiForWindow(_handle);
            if (!NativeMethods.MoveWindow(_handle, left, top, deferErase: true))
            {
                return false;
            }
            if (dpiBeforeMove == NativeMethods.GetDpiForWindow(_handle))
            {
                break;
            }
        }
        _player.SetRoamingAction(motion == RaceMotion.Running ? RoamingAction.Walk : RoamingAction.Idle);
        if (motion == RaceMotion.Stumble && _raceMotion != motion && !_player.IsReacting && _player.HasTouchAnimation)
        {
            _player.React();
        }
        _raceMotion = motion;
        _atPrimaryCorner = false;
        return true;
    }
}
