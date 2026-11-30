using System;
using System.Diagnostics;
using System.Windows;
using Bounds = ArkPet.Windows.Desktop.NativeMethods.WindowBounds;

namespace ArkPet.Windows.Desktop;

public partial class PetWindow
{
    private YieldPosition? _yieldPosition;
    private long? _yieldApproach;
    private long? _yieldClearSince;
    private long _yieldCooldown;

    internal bool IsYielding => _yieldPosition is not null;
    internal bool IsGoalWalking => _goalWalk is not null;
    internal bool SavedFacing => _yieldPosition?.Flipped ?? LayoutFlipped;

    internal void UpdateAutoYield(Point cursor, bool buttonsDown, long now)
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
        vicinity.Inflate(24 * scale, 24 * scale);
        if (buttonsDown || IsGoalWalking || IsMouseOver || artwork.Contains(cursor) || !vicinity.Contains(cursor) ||
            now < _yieldCooldown || !CanAcceptWalkGoal(allowStationary: true))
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
        var feet = GetFeet(bounds);
        double offset = (cursor.X < artwork.Left + artwork.Width / 2 ? 48 : -48) * scale;
        var clearArea = artwork;
        clearArea.Offset(offset, 0);
        clearArea.Inflate(24 * scale, 24 * scale);
        if (clearArea.Contains(cursor))
        {
            return;
        }

        var original = new YieldPosition(new Point(feet.X, feet.Y), artwork, IsFlipped);
        if (TryWalkTo(this, new Point(feet.X + offset, feet.Y), result =>
            {
                if (result == WalkResult.Unreachable)
                {
                    EndAutoYield(restore: true);
                }
            }, allowStationary: true))
        {
            _yieldPosition = original;
        }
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
            MoveFeetTo(original.Feet.X, original.Feet.Y);
            SetFlipped(original.Flipped);
        }
    }

    private sealed record YieldPosition(Point Feet, Rect Artwork, bool Flipped)
    {
        internal bool Returning { get; set; }
    }
}
