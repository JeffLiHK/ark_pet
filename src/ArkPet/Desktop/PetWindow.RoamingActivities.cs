using System;
using System.Windows;
using ArkPet.Windows.Media;
using Screen = System.Windows.Forms.Screen;
using Bounds = ArkPet.Windows.Desktop.NativeMethods.WindowBounds;

namespace ArkPet.Windows.Desktop;

public partial class PetWindow
{
    private bool _patrolPosition;
    private bool _idleCompanionRest;
    internal bool FollowLeader { get; private set; }
    internal double DesktopDpiScale => Math.Max(1, NativeMethods.GetDpiForWindow(_handle) / 96.0);
    internal double DesktopArtworkWidth => NativeMethods.GetWindowRect(_handle, out Bounds bounds)
        ? GetArtworkRect(bounds).Width : 90 * DesktopDpiScale;
    internal int DesktopFacingDirection => IsFlipped == _player.MoveFacesLeft ? 1 : -1;
    internal bool IsCompanionResting => _player.IsRestingPose;
    internal bool IsStableForPatrol => !IsPinned && !IsYielding && !IsStacked && !HasDesktopActivity &&
        !_movement.IsDragging && !CurrentWalkState.PausesForHover && _throwDisplay is null;

    internal void SetFollowLeader(bool follow)
    {
        if (FollowLeader == follow)
        {
            return;
        }
        FollowLeader = follow;
        DesktopStateChanged?.Invoke(this, EventArgs.Empty);
    }

    internal bool SharesPatrolSurface(PetWindow leader) =>
        Screen.FromHandle(_handle).DeviceName == Screen.FromHandle(leader._handle).DeviceName &&
        SameSurface(_support, leader._support);

    internal void SetPatrolPosition(bool active, object owner)
    {
        if (_patrolPosition == active)
        {
            return;
        }
        _patrolPosition = active;
        if (!active)
        {
            CancelGoalWalk(owner);
        }
        PauseRoaming();
    }

    internal void RetargetWalk(object owner, Point target)
    {
        if (!_movement.CanAcceptGoal(CurrentWalkState))
        {
            return;
        }

        if (_movement.Goal is { } current && Equals(current.Owner, owner) &&
            (current.Target.Destination - target).Length >= 18 * DesktopDpiScale)
        {
            CancelGoalWalk(owner);
        }
        TryWalkTo(owner, target, _ => { });
    }

    internal void SetCompanionRest(bool sit)
    {
        if (_press is null && !_player.IsReacting && !_voice.IsPlaying)
        {
            _player.SetRoamingAction(sit && _player.CanSit ? RoamingAction.Sit : RoamingAction.Idle);
        }
    }

    internal Point? IdleCompanionTarget(Point cursor, Point feet)
    {
        var screen = Screen.FromHandle(_handle).Bounds;
        if (!screen.Contains((int)cursor.X, (int)cursor.Y) || IsGoalWalking || IsYielding)
        {
            return null;
        }
        if (Settings.PhysicsModeEnabled && Math.Abs(feet.Y - cursor.Y) > 90 * DesktopDpiScale)
        {
            return null;
        }
        double x = cursor.X + (feet.X <= cursor.X ? -48 : 48) * DesktopDpiScale;
        return new Point(x, Settings.PhysicsModeEnabled ? feet.Y : cursor.Y);
    }

    internal void SetIdleCompanionRest()
    {
        _idleCompanionRest = true;
        _player.SetRoamingAction(_player.CanSit ? RoamingAction.Sit : _player.CanSleep ? RoamingAction.Sleep : RoamingAction.Idle);
    }

    internal void WakeIdleCompanion()
    {
        if (_idleCompanionRest)
        {
            _idleCompanionRest = false;
            PauseRoaming();
            if (IsVisible && _scenario == DesktopScenario.Daily)
            {
                ShowActivityBubble("!", TimeSpan.FromSeconds(0.8));
            }
        }
    }
}
