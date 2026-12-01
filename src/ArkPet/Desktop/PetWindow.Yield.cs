using System;
using System.Diagnostics;
using System.Windows;
using Bounds = ArkPet.Windows.Desktop.NativeMethods.WindowBounds;
using CursorPosition = System.Drawing.Point;
using Rectangle = System.Drawing.Rectangle;
using Screen = System.Windows.Forms.Screen;

namespace ArkPet.Windows.Desktop;

public partial class PetWindow
{
    private const double YieldClearanceDip = 24;
    private const double PreferredYieldDistanceDip = 48;
    private YieldPosition? _yieldPosition;
    private long? _yieldApproach;
    private long? _yieldClearSince;
    private long _yieldCooldown;

    internal bool IsYielding => _yieldPosition is not null;
    internal bool IsGoalWalking => _goalWalk is not null;
    internal bool SavedFacing => _yieldPosition?.Flipped ?? LayoutFlipped;

    internal void UpdateAutoYield(CursorPosition cursorPosition, bool buttonsDown, long now)
    {
        if (!Settings.AutoYieldEnabled || !EffectiveInteractionEnabled || !IsVisible || _scenario != DesktopScenario.Daily ||
            !SystemParameters.ClientAreaAnimation || HasDesktopActivity || IsStacked)
        {
            EndAutoYield(restore: true);
            return;
        }
        if (!NativeMethods.GetWindowRect(_handle, out Bounds bounds))
        {
            return;
        }

        double scale = NativeMethods.GetDpiForWindow(_handle) / 96.0;
        Rect artwork = GetArtworkRect(bounds);
        var cursor = new Point(cursorPosition.X, cursorPosition.Y);
        if (_yieldPosition is { } previous)
        {
            var activeArea = Rect.Union(artwork, previous.Artwork);
            activeArea.Inflate(64 * scale, 64 * scale);
            if (buttonsDown || activeArea.Contains(cursor))
            {
                _yieldClearSince = null;
                if (previous.Returning)
                {
                    CancelGoalWalk(this);
                }
            }
            else
            {
                _yieldClearSince ??= now;
                if (!IsGoalWalking && Stopwatch.GetElapsedTime(_yieldClearSince.Value, now).TotalMilliseconds >= 600 &&
                    CanAcceptWalkGoal(allowStationary: true))
                {
                    previous.Returning = TryWalkTo(this, previous.Feet, FinishYieldReturn, allowStationary: true);
                    if (!previous.Returning)
                    {
                        EndAutoYield(restore: true);
                    }
                }
            }
            return;
        }
        var vicinity = artwork;
        vicinity.Inflate(YieldClearanceDip * scale, YieldClearanceDip * scale);
        if (buttonsDown || IsGoalWalking || artwork.Contains(cursor) || !vicinity.Contains(cursor) ||
            now < _yieldCooldown || !CanAcceptWalkGoal(allowStationary: true) ||
            NativeMethods.WindowFromPoint(cursorPosition) == _handle)
        {
            _yieldApproach = null;
            return;
        }

        _yieldApproach ??= now;
        if (Stopwatch.GetElapsedTime(_yieldApproach.Value, now).TotalMilliseconds < 150)
        {
            return;
        }
        _yieldApproach = null;
        var anchor = GetFeet(bounds);
        var feet = new Point(anchor.X, anchor.Y);
        if (FindYieldDestination(cursor, artwork, feet, bounds, scale, now) is { } destination &&
            TryWalkTo(this, destination, result =>
            {
                if (result == WalkResult.Unreachable)
                {
                    EndAutoYield(restore: true);
                }
            }, allowStationary: true))
        {
            _yieldPosition = new YieldPosition(feet, artwork, IsFlipped);
        }
    }

    private Point? FindYieldDestination(Point cursor, Rect artwork, Point feet, Bounds bounds, double scale, long now)
    {
        var area = Rectangle.Intersect(GetActivityArea(out _), Screen.FromHandle(_handle).Bounds);
        int horizontalDirection = cursor.X < artwork.Left + artwork.Width / 2 ? 1 : -1;
        int verticalDirection = cursor.Y < artwork.Top + artwork.Height / 2 ? 1 : -1;
        ReadOnlySpan<(bool Horizontal, int Direction)> directions =
            [(true, horizontalDirection), (true, -horizontalDirection),
             (false, verticalDirection), (false, -verticalDirection)];

        foreach (var (horizontal, direction) in directions)
        {
            if (!horizontal && Settings.PhysicsModeEnabled)
            {
                break;
            }

            // Leave room for the footprint to change when the pet turns toward its destination.
            Rect footprint = artwork;
            bool flippedForWalk = (direction < 0) != _player.MoveFacesLeft;
            if (horizontal && flippedForWalk != IsFlipped)
            {
                footprint.Union(new Rect(2 * feet.X - artwork.Right, artwork.Top, artwork.Width, artwork.Height));
            }

            double pointer = horizontal ? cursor.X : cursor.Y;
            double nearEdge = horizontal ? footprint.Left : footprint.Top;
            double farEdge = horizontal ? footprint.Right : footprint.Bottom;
            double room = direction > 0
                ? (horizontal ? area.Right : area.Bottom) - farEdge
                : nearEdge - (horizontal ? area.Left : area.Top);
            double gap = direction > 0 ? nearEdge - pointer : pointer - farEdge;
            bool movesTowardCursor = direction > 0
                ? pointer > (horizontal ? artwork.Right : artwork.Bottom)
                : pointer < (horizontal ? artwork.Left : artwork.Top);
            double minimum = Math.Max(1, Math.Floor(YieldClearanceDip * scale - gap) + 1);
            if (movesTowardCursor || room < minimum)
            {
                continue;
            }

            double distance = Math.Clamp(Math.Round(PreferredYieldDistanceDip * scale), minimum, Math.Floor(room));
            Vector movement = horizontal ? new Vector(direction, 0) : new Vector(0, direction);
            Point preferred = feet + movement * distance;
            if (IsGoalReachable(preferred, bounds, _support, now))
            {
                return preferred;
            }

            Point shorter = feet + movement * minimum;
            if (distance > minimum && IsGoalReachable(shorter, bounds, _support, now))
            {
                return shorter;
            }
        }
        return null;
    }

    private void FinishYieldReturn(WalkResult result)
    {
        if (_yieldPosition is { } original)
        {
            original.Returning = false;
            if (result != WalkResult.Cancelled)
            {
                EndAutoYield(restore: true);
            }
        }
    }

    internal void EndAutoYield(bool restore)
    {
        _yieldApproach = null;
        _yieldClearSince = null;
        if (_yieldPosition is not { } original)
        {
            return;
        }
        _yieldPosition = null;
        CancelGoalWalk(this);
        _yieldCooldown = Stopwatch.GetTimestamp() + 2 * Stopwatch.Frequency;
        if (restore && NativeMethods.GetWindowRect(_handle, out Bounds bounds) &&
            IsGoalReachable(original.Feet, bounds, _support, Stopwatch.GetTimestamp()))
        {
            SetFlipped(original.Flipped);
            MoveFeetTo(original.Feet.X, original.Feet.Y);
        }
    }

    private sealed record YieldPosition(Point Feet, Rect Artwork, bool Flipped)
    {
        internal bool Returning { get; set; }
    }
}
