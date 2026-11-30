using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using ArkPet.Windows.Desktop;
using Microsoft.Win32;

namespace ArkPet.Windows;

public partial class App
{
    private readonly object _queueGoalOwner = new();
    private readonly List<Point> _leaderPath = [];
    private readonly object _idleGoalOwner = new();
    private TimeSpan _nextQueueSample;
    private TimeSpan _nextIdleSample;
    private bool _sessionLocked;
    private uint? _idleEpisode;
    private PetWindow? _idleCompanion;

    private void UpdateRoamingActivities(TimeSpan now)
    {
        bool active = _settings.FreeModeEnabled && EffectiveScenario == DesktopScenario.Daily && !_sessionLocked &&
            _chase is null && _race is null;
        if (active)
        {
            UpdatePetEncounters(now);
        }
        if (now >= _nextQueueSample || !active)
        {
            _nextQueueSample = now + TimeSpan.FromMilliseconds(200);
            UpdatePatrol(active);
        }
        if (now >= _nextIdleSample || !active)
        {
            _nextIdleSample = now + TimeSpan.FromSeconds(1);
            UpdateIdleCompanion(active);
        }
    }

    private void UpdatePatrol(bool active)
    {
        if (!active || _primary?.Window is not { IsVisible: true, IsPinned: false, IsYielding: false } leader ||
            leader.DesktopFeet is not { } leadFeet || !leader.IsStableForPatrol)
        {
            _leaderPath.Clear();
            foreach (PetEntry pet in _pets)
            {
                pet.Window.SetPatrolPosition(false, _queueGoalOwner);
            }
            return;
        }
        if (_leaderPath.Count > 0 && (_leaderPath[^1] - leadFeet).Length > 160 * leader.DesktopDpiScale)
        {
            _leaderPath.Clear();
        }
        if (_leaderPath.Count == 0 || (_leaderPath[^1] - leadFeet).Length >= 2)
        {
            _leaderPath.Add(leadFeet);
            if (_leaderPath.Count > 256)
            {
                _leaderPath.RemoveAt(0);
            }
        }

        double spacing = leader.DesktopArtworkWidth / 2;
        foreach (PetEntry pet in Pets)
        {
            PetWindow follower = pet.Window;
            if (pet == _primary || !follower.FollowLeader || !follower.SharesPatrolSurface(leader) ||
                follower.DesktopFeet is not { } feet || !follower.IsStableForPatrol)
            {
                follower.SetPatrolPosition(false, _queueGoalOwner);
                continue;
            }
            double halfWidth = follower.DesktopArtworkWidth / 2;
            spacing += halfWidth + 12 * leader.DesktopDpiScale;
            Point target = PointBehindLeader(leadFeet, spacing, leader.DesktopFacingDirection);
            spacing += halfWidth;
            if (!follower.CanWalkTo(target))
            {
                follower.SetPatrolPosition(false, _queueGoalOwner);
                continue;
            }

            follower.SetPatrolPosition(true, _queueGoalOwner);
            if ((target - feet).Length <= 10 * follower.DesktopDpiScale)
            {
                follower.CancelGoalWalk(_queueGoalOwner);
                follower.SetCompanionRest(leader.IsCompanionResting);
            }
            else
            {
                follower.RetargetWalk(_queueGoalOwner, target);
            }
        }
    }

    private Point PointBehindLeader(Point lead, double distance, int direction)
    {
        Point end = lead;
        for (int index = _leaderPath.Count - 1; index >= 0; index--)
        {
            Point start = _leaderPath[index];
            Vector segment = start - end;
            if (segment.Length >= distance)
            {
                return end + segment * (distance / segment.Length);
            }
            distance -= segment.Length;
            end = start;
        }
        return end - new Vector(distance * direction, 0);
    }

    private void UpdateIdleCompanion(bool active)
    {
        if (!active || _settings.CursorCompanionMinutes == 0 ||
            !NativeMethods.TryGetLastInput(out uint input, out uint idle) ||
            idle < _settings.CursorCompanionMinutes * 60_000u)
        {
            if (_idleCompanion is { } companion)
            {
                _idleCompanion = null;
                companion.CancelGoalWalk(_idleGoalOwner);
                companion.WakeIdleCompanion();
            }
            _idleEpisode = null;
            return;
        }
        if (_idleEpisode == input || !NativeMethods.GetCursorPos(out var cursor))
        {
            return;
        }
        _idleEpisode = input;
        var point = new Point(cursor.X, cursor.Y);
        foreach (var candidate in _pets.Where(pet => !pet.Window.FollowLeader)
            .Select(pet => (pet.Window, Feet: pet.Window.DesktopFeet))
            .Where(candidate => candidate.Feet.HasValue)
            .OrderBy(candidate => (candidate.Feet!.Value - point).LengthSquared))
        {
            if (candidate.Window.IdleCompanionTarget(point, candidate.Feet!.Value) is { } target &&
                candidate.Window.TryWalkTo(_idleGoalOwner, target, result =>
                {
                    if (result == WalkResult.Arrived)
                    {
                        candidate.Window.SetIdleCompanionRest();
                    }
                    else if (ReferenceEquals(_idleCompanion, candidate.Window))
                    {
                        _idleCompanion = null;
                    }
                }))
            {
                _idleCompanion = candidate.Window;
                return;
            }
        }
    }

    private void DesktopSessionChanged(object sender, SessionSwitchEventArgs e)
    {
        if (e.Reason is SessionSwitchReason.SessionLock or SessionSwitchReason.SessionUnlock)
        {
            _ = Dispatcher.InvokeAsync(() =>
            {
                _sessionLocked = e.Reason == SessionSwitchReason.SessionLock;
                ObserveCompanionship();
                if (_sessionLocked)
                {
                    UpdateRoamingActivities(_automationClock.Elapsed);
                }
            });
        }
    }
}
