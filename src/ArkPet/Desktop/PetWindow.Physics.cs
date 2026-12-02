using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Windows;
using ArkPet.Windows.Media;
using Point = System.Drawing.Point;
using PointF = System.Drawing.PointF;
using Rectangle = System.Drawing.Rectangle;
using Screen = System.Windows.Forms.Screen;
using WindowBounds = ArkPet.Windows.Desktop.NativeMethods.WindowBounds;

namespace ArkPet.Windows.Desktop;

public partial class PetWindow
{
    private const double GravityDip = 1400;
    private const double TerminalSpeedDip = 1800;
    private double _fallSpeedDip;
    private double _fallRemainder;
    private double _throwSpeedX;
    private double _throwRemainderX;
    private Rectangle? _throwDisplay;
    private int? _lastPhysicsTop;
    private DesktopSurface? _support;

    private bool TryStartThrow(double x, double y)
    {
        if (!Settings.PhysicsModeEnabled || !SystemParameters.ClientAreaAnimation ||
            !NativeMethods.GetWindowRect(_handle, out WindowBounds bounds))
        {
            return false;
        }

        ResetPhysicsPosition();
        _throwDisplay = Screen.FromHandle(_handle).Bounds;
        _throwSpeedX = x;
        _fallSpeedDip = y;
        _lastPhysicsTop = bounds.Top;
        return true;
    }

    private void ResetPhysicsPosition()
    {
        _fallSpeedDip = 0;
        _fallRemainder = 0;
        _throwDisplay = null;
        _throwSpeedX = 0;
        _throwRemainderX = 0;
        _lastPhysicsTop = null;
        _support = null;
    }

    private void UpdatePhysics(double elapsed, long now)
    {
        if (!NativeMethods.GetWindowRect(_handle, out WindowBounds bounds))
        {
            ResetPhysicsPosition();
            return;
        }

        if (_lastPhysicsTop != bounds.Top)
        {
            ResetPhysicsPosition();
        }

        double dpiScale = NativeMethods.GetDpiForWindow(_handle) / 96.0;
        double padding = _effectPadding * dpiScale;
        double width = bounds.Width - 2 * padding;
        double height = bounds.Height - 2 * padding;
        double anchorX = FacingTransform.ScaleX < 0 ? 1 - _scaleAnchor.X : _scaleAnchor.X;
        int contactX = bounds.Left + (int)Math.Round(padding + anchorX * width);
        double contactOffset = padding + _artworkBounds.Bottom * height;
        double contactY = bounds.Top + contactOffset + _fallRemainder;
        bool isThrown = _throwDisplay is not null;
        var display = _throwDisplay ?? Screen.FromPoint(new Point(contactX,
            (int)Math.Round(bounds.Top + padding + _artworkBounds.Top * height))).Bounds;
        double targetX = contactX + _throwRemainderX + _throwSpeedX * elapsed * dpiScale;
        if (isThrown)
        {
            var artwork = GetArtworkRect(bounds);
            double minX = display.Left + contactX - artwork.Left;
            double maxX = display.Right + contactX - artwork.Right;
            double clamped = Math.Clamp(targetX, minX, Math.Max(minX, maxX));
            if (clamped != targetX)
            {
                _throwSpeedX = 0;
                targetX = clamped;
            }
        }
        int surfaceX = Math.Clamp((int)Math.Round(targetX), display.Left, display.Right - 1);
        // A frame at the top of the monitor cannot support the pet if its artwork would be clipped.
        double minimumTop = display.Top + _artworkBounds.Height * height;
        double nextSpeed = Math.Min(TerminalSpeedDip, _fallSpeedDip + GravityDip * elapsed);
        double nextY = contactY + (_fallSpeedDip + nextSpeed) * 0.5 * elapsed * dpiScale;
        if (isThrown && nextY < minimumTop)
        {
            nextY = minimumTop;
            nextSpeed = Math.Max(0, nextSpeed);
        }

        DesktopSurface? nextSupport = nextY >= contactY
            ? DesktopSurface.FindSupport(display, surfaceX, contactY, nextY, minimumTop, _support, now)
            : null;
        if (DesktopStackRules.IsGentleLanding(contactY, nextY, nextSpeed) &&
            TryLandOnPet(display, contactX, Math.Max(minimumTop, contactY - 1), nextY, nextSupport))
        {
            return;
        }
        _support = nextSupport;
        double targetY = (_support is { } support ? support.Top : nextY) - contactOffset;
        int top = (int)Math.Round(targetY);
        int left = bounds.Left + surfaceX - contactX;
        if ((top != bounds.Top || left != bounds.Left) &&
            !NativeMethods.MoveWindow(_handle, left, top, deferErase: true))
        {
            ResetPhysicsPosition();
            return;
        }

        _lastPhysicsTop = top;
        _fallRemainder = targetY - top;
        _throwRemainderX = isThrown ? targetX - surfaceX : 0;
        _fallSpeedDip = _support is null ? nextSpeed : 0;
        if (isThrown && _support is not null)
        {
            _throwDisplay = null;
            _throwSpeedX = 0;
            _throwRemainderX = 0;
            DragCompleted?.Invoke(this, EventArgs.Empty);
        }
        if (_support is not null || top != bounds.Top || left != bounds.Left)
        {
            _atPrimaryCorner = false;
        }
    }

    private RoamingAction GetPhysicsAction()
    {
        if (!Settings.PhysicsModeEnabled)
        {
            return RoamingAction.Idle;
        }

        return _support?.Kind switch
        {
            DesktopSurfaceKind.Window => RoamingAction.Sit,
            DesktopSurfaceKind.Taskbar when !WalkEnabled || !_player.CanWalk => RoamingAction.Sleep,
            _ => RoamingAction.Idle
        };
    }

    private sealed class DragMotion
    {
        private readonly Queue<(long Time, PointF Feet)> _samples = new();
        private uint _dpi;
        private (long Time, PointF Feet) _latest;

        internal void Record(PointF feet, uint dpi)
        {
            if (dpi == 0)
            {
                return;
            }
            if (_dpi != dpi)
            {
                _samples.Clear();
                _dpi = dpi;
            }

            long time = Stopwatch.GetTimestamp();
            while (_samples.TryPeek(out var sample) && Stopwatch.GetElapsedTime(sample.Time, time).TotalMilliseconds > 100)
            {
                _samples.Dequeue();
            }
            _samples.Enqueue((time, feet));
            _latest = (time, feet);
        }

        internal bool TryGetVelocity(out double x, out double y)
        {
            x = y = 0;
            if (!_samples.TryPeek(out var first))
            {
                return false;
            }

            double seconds = Stopwatch.GetElapsedTime(first.Time, _latest.Time).TotalSeconds;
            if (seconds < 0.015)
            {
                return false;
            }

            double scale = 96.0 / _dpi / seconds;
            x = (_latest.Feet.X - first.Feet.X) * scale;
            y = (_latest.Feet.Y - first.Feet.Y) * scale;
            double speed = Math.Sqrt(x * x + y * y);
            if (speed < 120)
            {
                return false;
            }

            double multiplier = Math.Min(1, 900 / speed);
            x *= multiplier;
            y *= multiplier;
            return true;
        }
    }
}
