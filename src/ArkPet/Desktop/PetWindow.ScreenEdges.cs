using System;
using System.Diagnostics;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using ArkPet.Windows.Media;
using Point = System.Drawing.Point;
using PointF = System.Drawing.PointF;
using Rectangle = System.Drawing.Rectangle;
using Screen = System.Windows.Forms.Screen;
using WindowBounds = ArkPet.Windows.Desktop.NativeMethods.WindowBounds;
using WindowSnapshot = ArkPet.Windows.Desktop.NativeMethods.WindowSnapshot;

namespace ArkPet.Windows.Desktop;

public partial class PetWindow
{
    private const double PeekDuration = 3;
    private ScreenEdgeActivity? _screenEdgeActivity;
    private long _nextPeekAt = Stopwatch.GetTimestamp() + 60 * Stopwatch.Frequency;
    private long _nextPortalAt;
    internal bool HasScreenEdgeActivity => _screenEdgeActivity is not null;

    private bool CanStartScreenEdgeActivity => WalkEnabled && IsVisible && !IsPinned && !IsGoalWalking && !IsYielding &&
        !IsStacked && !HasDesktopActivity &&
        !_patrolPosition && !_idleCompanionRest &&
        _press is null && !IsMouseOver && !ContextMenu.IsOpen && !_player.IsReacting && !_voice.IsPlaying &&
        (!Settings.PhysicsModeEnabled || _support is not null && _throwDisplay is null);

    private bool TryUseScreenEdge(int direction, string displayId, long now)
    {
        if (!CanStartScreenEdgeActivity || !NativeMethods.GetWindowRect(_handle, out WindowBounds bounds) ||
            FindDisplay(displayId) is not { } source)
        {
            return false;
        }

        PointF feet = GetFeet(bounds);
        Screen[] displays = Screen.AllScreens;
        int? adjacent = ScreenEdgeGeometry.FindAdjacentDisplay(source.Bounds,
            displays.Select(display => display.Bounds).ToArray(), direction, feet.Y);
        bool canTeleport = Settings.CrossDisplayPortalsEnabled && Activity.Scope == ActivityScope.CurrentDisplay &&
            SystemParameters.ClientAreaAnimation;
        if (canTeleport && adjacent is { } index)
        {
            if (now < _nextPortalAt)
            {
                return false;
            }

            Screen destination = displays[index];
            _nextPortalAt = now + 5 * Stopwatch.Frequency;
            var trip = new PortalTrip(now, source.DeviceName, source.Bounds, feet, CaptureDesktopPosition(),
                direction, destination.DeviceName, destination.Bounds, WorkingArea(source));
            _screenEdgeActivity = trip;
            PauseRoaming();
            _player.SetRoamingAction(RoamingAction.Idle);
            PortalDoor.SetArtwork(_portalArtwork, arriving: false);
            PlacePortalDoor(trip.SourceBounds);
            UpdatePortalEffect(trip, now);
            return true;
        }

        if (!EffectiveInteractionEnabled || now < _nextPeekAt)
        {
            return false;
        }

        int edge = direction < 0 ? source.Bounds.Left : source.Bounds.Right;
        BeginPeek(source, feet, edge, -direction, now, window: null);
        return true;
    }

    private bool TryPeekAtForegroundWindow(long now)
    {
        if (now < _nextPeekAt || !CanStartScreenEdgeActivity || !EffectiveInteractionEnabled ||
            !NativeMethods.GetWindowRect(_handle, out WindowBounds bounds))
        {
            return false;
        }

        PointF feet = GetFeet(bounds);
        Screen screen = Screen.FromPoint(Point.Round(feet));
        Rect artwork = GetArtworkRect(bounds);
        Rectangle area = GetActivityArea(out _);
        if (NativeMethods.GetForegroundSnapshot() is { } window &&
            artwork.Top >= window.Bounds.Top && artwork.Bottom <= window.Bounds.Bottom)
        {
            int edge = feet.X < window.Bounds.Left + window.Bounds.Width / 2.0 ? window.Bounds.Left : window.Bounds.Right;
            int visibleSide = edge == window.Bounds.Left ? -1 : 1;
            double outside = (feet.X - edge) * visibleSide;
            double width = artwork.Width;
            double destinationFeetX = ScreenEdgeGeometry.PeekLeft(edge, visibleSide, width, 1.0 / 3) + feet.X - artwork.Left;
            if (outside >= 0 && outside <= width * 1.25 &&
                edge + visibleSide * width >= area.Left && edge + visibleSide * width <= area.Right &&
                (!Settings.PhysicsModeEnabled || HasSupportAt(destinationFeetX, _support, now)))
            {
                BeginPeek(screen, feet, edge, visibleSide, now, window);
                return true;
            }
        }

        // With reduced motion, a pet already at an outer edge can still peek without a walking animation.
        if (!SystemParameters.ClientAreaAnimation)
        {
            Rectangle display = screen.Bounds;
            if (area.Left == display.Left && Math.Abs(artwork.Left - display.Left) <= 2)
            {
                return TryUseScreenEdge(-1, screen.DeviceName, now);
            }
            if (area.Right == display.Right && Math.Abs(artwork.Right - display.Right) <= 2)
            {
                return TryUseScreenEdge(1, screen.DeviceName, now);
            }
        }
        return false;
    }

    private void BeginPeek(Screen source, PointF feet, int edge, int visibleSide, long now, WindowSnapshot? window)
    {
        var peek = new EdgePeek(now, source.DeviceName, source.Bounds, feet, CaptureDesktopPosition(), edge, visibleSide, window);
        _screenEdgeActivity = peek;
        _nextPeekAt = now + 60 * Stopwatch.Frequency;
        if (window is { } target)
        {
            peek.Events = new NativeMethods.WindowEventSubscription(target.Identity, destroyed =>
            {
                peek.TargetDestroyed |= destroyed;
                peek.NextCheck = 0;
            });
        }
        PauseRoaming();
        _player.SetRoamingAction(RoamingAction.Idle);
        ApplyPeekPlacement(peek, SystemParameters.ClientAreaAnimation ? 0 : 1.0 / 3);
    }

    private bool UpdateScreenEdgeActivity(long now)
    {
        if (_screenEdgeActivity is not { } activity)
        {
            return false;
        }

        if (_scenario != DesktopScenario.Daily || !WalkEnabled || activity is EdgePeek && !EffectiveInteractionEnabled ||
            activity is PortalTrip && (!Settings.CrossDisplayPortalsEnabled || !SystemParameters.ClientAreaAnimation) ||
            now >= activity.NextCheck && !CheckScreenEdgeActivity(activity, now))
        {
            EndScreenEdgeActivity(restore: true);
            return true;
        }

        double elapsed = Stopwatch.GetElapsedTime(activity.Started, now).TotalSeconds;
        if (activity is EdgePeek peek)
        {
            if (_press is not null)
            {
                return true;
            }
            if (elapsed >= PeekDuration)
            {
                EndScreenEdgeActivity(restore: true);
            }
            else
            {
                double reveal = SystemParameters.ClientAreaAnimation
                    ? Math.Clamp(Math.Min(elapsed, PeekDuration - elapsed) / 0.15, 0, 1) / 3
                    : 1.0 / 3;
                if (reveal != peek.Reveal)
                {
                    ApplyPeekPlacement(peek, reveal);
                }
            }
        }
        else if (activity is PortalTrip trip)
        {
            UpdatePortalEffect(trip, now);
        }
        return true;
    }

    private bool CheckScreenEdgeActivity(ScreenEdgeActivity activity, long now)
    {
        activity.NextCheck = now + Stopwatch.Frequency / 10;
        if (FindDisplay(activity.Source) is not { } source || source.Bounds != activity.SourceBounds)
        {
            return false;
        }
        if (activity is PortalTrip trip)
        {
            if (FindDisplay(trip.Destination) is not { } destination || destination.Bounds != trip.DestinationBounds)
            {
                return false;
            }
            PlacePortalDoor(trip.ArrivalStarted is null ? source.Bounds : destination.Bounds);
            return true;
        }
        return activity is not EdgePeek { Window: { } target } peek ||
            !peek.TargetDestroyed && NativeMethods.GetForegroundSnapshot() == target;
    }

    private void ApplyPeekPlacement(EdgePeek peek, double reveal)
    {
        peek.Reveal = reveal;
        // Move and clip in physical pixels so a neighbouring monitor cannot see the covered part.
        for (int pass = 0; pass < 2 && NativeMethods.GetWindowRect(_handle, out WindowBounds bounds); pass++)
        {
            Rect artwork = GetArtworkRect(bounds);
            PointF feet = GetFeet(bounds);
            double x = ScreenEdgeGeometry.PeekLeft(peek.Edge, peek.VisibleSide, artwork.Width, reveal);
            MovePet(bounds, bounds.Left + (int)Math.Round(x - artwork.Left),
                bounds.Top + (int)Math.Round(peek.Origin.Y - feet.Y));
        }
        if (!NativeMethods.GetWindowRect(_handle, out WindowBounds positioned))
        {
            return;
        }
        double dpi = Math.Max(1, NativeMethods.GetDpiForWindow(_handle)) / 96.0;
        int left = Math.Max(positioned.Left, peek.SourceBounds.Left);
        int right = Math.Min(positioned.Right, peek.SourceBounds.Right);
        int top = Math.Max(positioned.Top, peek.SourceBounds.Top);
        int bottom = Math.Min(positioned.Bottom, peek.SourceBounds.Bottom);
        if (peek.VisibleSide < 0)
        {
            right = Math.Min(right, peek.Edge);
        }
        else
        {
            left = Math.Max(left, peek.Edge);
        }
        PetContent.Clip = new RectangleGeometry(new Rect((left - positioned.Left) / dpi, (top - positioned.Top) / dpi,
            Math.Max(0, right - left) / dpi, Math.Max(0, bottom - top) / dpi));
    }

    private void UpdatePortalEffect(PortalTrip trip, long now)
    {
        double elapsed = Stopwatch.GetElapsedTime(trip.ArrivalStarted ?? trip.Started, now).TotalSeconds;
        if (elapsed >= PortalEffect.PhaseSeconds)
        {
            if (trip.ArrivalStarted is not null)
            {
                EndScreenEdgeActivity(restore: false);
                return;
            }

            PortalDoor.Opacity = 0;
            ArtworkCanvas.Opacity = 0;
            if (!MoveToPortalDestination(trip))
            {
                EndScreenEdgeActivity(restore: true);
                return;
            }

            trip.ArrivalStarted = now;
            PortalDoor.SetArtwork(_portalArtwork, arriving: true);
            PlacePortalDoor(trip.DestinationBounds);
            elapsed = 0;
        }

        (PortalDoor.Opacity, ArtworkCanvas.Opacity) = PortalEffect.Sample(elapsed, trip.ArrivalStarted is not null);
    }

    private void PlacePortalDoor(Rectangle display)
    {
        if (!NativeMethods.GetWindowRect(_handle, out WindowBounds bounds))
        {
            return;
        }

        Rectangle viewport = Rectangle.Intersect(display, Rectangle.FromLTRB(bounds.Left, bounds.Top, bounds.Right, bounds.Bottom));
        Rect placement = ScreenEdgeGeometry.PlacePortal(GetArtworkRect(bounds), viewport);
        if (placement.IsEmpty)
        {
            PortalDoor.Visibility = Visibility.Collapsed;
            return;
        }

        double dpi = Math.Max(1, NativeMethods.GetDpiForWindow(_handle)) / 96.0;
        Canvas.SetLeft(PortalDoor, (placement.Left - bounds.Left) / dpi);
        Canvas.SetTop(PortalDoor, (placement.Top - bounds.Top) / dpi);
        PortalDoor.Width = placement.Width / dpi;
        PortalDoor.Height = placement.Height / dpi;
        PortalDoor.Visibility = Visibility.Visible;
    }

    private bool MoveToPortalDestination(PortalTrip trip)
    {
        if (FindDisplay(trip.Destination) is not { } display || display.Bounds != trip.DestinationBounds)
        {
            return false;
        }
        Rectangle work = WorkingArea(display);
        double targetY = ScreenEdgeGeometry.MapHeight(trip.Origin.Y, trip.SourceWork, work);
        for (int pass = 0; pass < 2 && NativeMethods.GetWindowRect(_handle, out WindowBounds bounds); pass++)
        {
            double dpi = NativeMethods.GetDpiForWindow(_handle) / 96.0;
            Rect artwork = GetArtworkRect(bounds);
            PointF feet = GetFeet(bounds);
            double inset = Math.Min(work.Width / 4.0, artwork.Width + 6 * dpi);
            double x = trip.Direction > 0 ? work.Left + inset : work.Right - inset - artwork.Width;
            x = Math.Clamp(x, work.Left, Math.Max(work.Left, work.Right - artwork.Width));
            double minY = work.Top + Math.Max(0, feet.Y - artwork.Top);
            double maxY = work.Bottom - Math.Max(0, artwork.Bottom - feet.Y) - (Settings.PhysicsModeEnabled ? 1 : 0);
            double y = Math.Clamp(targetY, Math.Min(minY, maxY), Math.Max(minY, maxY));
            MovePet(bounds, bounds.Left + (int)Math.Round(x - artwork.Left), bounds.Top + (int)Math.Round(y - feet.Y));
        }
        _atPrimaryCorner = false;
        return true;
    }

    private bool TryDismissPeek()
    {
        if (_screenEdgeActivity is not EdgePeek)
        {
            return false;
        }
        EndScreenEdgeActivity(restore: true);
        return true;
    }

    private void CancelPortalTrip()
    {
        if (_screenEdgeActivity is PortalTrip)
        {
            EndScreenEdgeActivity(restore: false);
        }
    }

    private void EndScreenEdgeActivity(bool restore)
    {
        if (_screenEdgeActivity is not { } activity)
        {
            return;
        }
        _screenEdgeActivity = null;
        PetContent.Clip = null;
        PortalDoor.Opacity = 0;
        PortalDoor.Visibility = Visibility.Collapsed;
        ArtworkCanvas.Opacity = 1;
        if (activity is EdgePeek peek)
        {
            peek.Events?.Dispose();
        }
        if (restore && FindDisplay(activity.Source) is { } source && source.Bounds == activity.SourceBounds)
        {
            for (int pass = 0; pass < 2 && NativeMethods.GetWindowRect(_handle, out WindowBounds bounds); pass++)
            {
                PointF feet = GetFeet(bounds);
                MovePet(bounds, bounds.Left + (int)Math.Round(activity.Origin.X - feet.X),
                    bounds.Top + (int)Math.Round(activity.Origin.Y - feet.Y));
            }
        }
        else if (restore)
        {
            RecoverPlacement();
        }
        if (activity is PortalTrip)
        {
            ResetPhysicsPosition();
        }
        PauseRoaming();
    }

    private static Screen? FindDisplay(string name) => Screen.AllScreens.FirstOrDefault(screen => screen.DeviceName == name);

    private abstract record ScreenEdgeActivity(long Started, string Source, Rectangle SourceBounds, PointF Origin,
        DesktopPosition? SavedPosition)
    {
        internal long NextCheck { get; set; } = Started;
    }

    private sealed record EdgePeek(long Started, string Source, Rectangle SourceBounds, PointF Origin,
        DesktopPosition? SavedPosition, int Edge, int VisibleSide, WindowSnapshot? Window)
        : ScreenEdgeActivity(Started, Source, SourceBounds, Origin, SavedPosition)
    {
        internal double Reveal { get; set; }
        internal NativeMethods.WindowEventSubscription? Events { get; set; }
        internal bool TargetDestroyed { get; set; }
    }

    private sealed record PortalTrip(long Started, string Source, Rectangle SourceBounds, PointF Origin,
        DesktopPosition? SavedPosition, int Direction, string Destination, Rectangle DestinationBounds, Rectangle SourceWork)
        : ScreenEdgeActivity(Started, Source, SourceBounds, Origin, SavedPosition)
    {
        internal long? ArrivalStarted { get; set; }
    }
}
