using System;
using System.Diagnostics;
using System.Drawing;
using System.Linq;
using System.Windows.Interop;
using Screen = System.Windows.Forms.Screen;
using WindowBounds = ArkPet.Windows.Desktop.NativeMethods.WindowBounds;

namespace ArkPet.Windows.Desktop;

internal enum DesktopScenario { Daily, Focus, Hidden }
internal enum ActivityScope { CurrentDisplay, SelectedDisplay, Corner }
internal enum ActivityCorner { TopLeft, TopRight, BottomLeft, BottomRight }
internal sealed record ActivityArea(ActivityScope Scope = ActivityScope.CurrentDisplay,
    string? Display = null, ActivityCorner Corner = ActivityCorner.BottomRight);

public partial class PetWindow
{
    private bool _pairReaction;
    private long? _lastBattleTimestamp;
    private TimeSpan? _nextCursorBattle;
    internal event EventHandler? BattleEasterEggChanged;
    internal bool AllowPetInteraction { get; private set; } = SavedPet.DefaultInteraction;
    internal bool BattleEasterEggEnabled { get; private set; }
    internal bool HasBattleAnimation => _player.HasBattleAnimation;
    internal bool CanInteractWithPet => AllowPetInteraction && EffectiveInteractionEnabled && IsVisible &&
        _scenario == DesktopScenario.Daily && HasOutfit && !IsPinned && !HasScreenEdgeActivity &&
        !HasDesktopActivity && !IsStacked && _throwDisplay is null && _press is null &&
        !IsGoalWalking && !IsYielding && !ContextMenu.IsOpen && !_player.IsReacting && !_voice.IsPlaying;

    internal bool CanMeetAtSameLevel(PetWindow other) => _handle != IntPtr.Zero && other._handle != IntPtr.Zero &&
        Screen.FromHandle(_handle).DeviceName == Screen.FromHandle(other._handle).DeviceName &&
        (_support is null || other._support is null || SameSurface(_support, other._support));

    internal bool IsReadyForRoamingEncounter => !Settings.PhysicsModeEnabled || _support is not null;

    internal System.Threading.Tasks.Task PlayRelationshipVoiceAsync(string lineId) =>
        Settings.VoiceVolumePercent > 0 ? _voice.PlayRandomAsync([], requestedLine: lineId) :
        System.Threading.Tasks.Task.CompletedTask;
    internal System.Windows.Point? DesktopFeet
    {
        get
        {
            if (!NativeMethods.GetWindowRect(_handle, out WindowBounds bounds))
            {
                return null;
            }
            PointF feet = GetFeet(bounds);
            return new System.Windows.Point(feet.X, feet.Y);
        }
    }

    internal void SetPetInteraction(bool allowed)
    {
        AllowPetInteraction = allowed;
        DesktopStateChanged?.Invoke(this, EventArgs.Empty);
    }

    internal void SetBattleEasterEgg(bool enabled)
    {
        if (BattleEasterEggEnabled == enabled)
        {
            return;
        }

        BattleEasterEggEnabled = enabled;
        _nextCursorBattle = null;
        if (!enabled)
        {
            _player.CancelBattle();
        }
        BattleEasterEggChanged?.Invoke(this, EventArgs.Empty);
        DesktopStateChanged?.Invoke(this, EventArgs.Empty);
    }

    internal void UpdateCursorBattle(TimeSpan now)
    {
        if (!HasBattleAnimation || !BattleEasterEggEnabled || _scenario != DesktopScenario.Daily || !IsVisible)
        {
            _nextCursorBattle = null;
            return;
        }

        if (_nextCursorBattle is null)
        {
            _nextCursorBattle = now + TimeSpan.FromSeconds(Random.Shared.Next(45, 91));
        }
        if (now >= _nextCursorBattle)
        {
            _nextCursorBattle = null;
            PlayBattleTowardCursor();
        }
    }

    internal bool PlayBattleTowardCursor()
    {
        return NativeMethods.GetCursorPos(out var cursor) && DesktopFeet is { } feet &&
            TryPlayBattle(cursor.X - feet.X, sparring: false);
    }

    private bool TryPlayBattle(double offsetX, bool sparring)
    {
        if (!BattleEasterEggEnabled || !System.Windows.SystemParameters.ClientAreaAnimation || !IsVisible ||
            !EffectiveInteractionEnabled || _scenario != DesktopScenario.Daily || IsPinned || IsStacked || IsYielding ||
            HasDesktopActivity || HasScreenEdgeActivity || _throwDisplay is not null || _press is not null ||
            IsGoalWalking || _voice.IsPlaying || !IsReadyForRoamingEncounter ||
            (_lastBattleTimestamp is { } previous && Stopwatch.GetElapsedTime(previous) < TimeSpan.FromSeconds(30)) ||
            !_player.PlayBattle(sparring))
        {
            return false;
        }

        _lastBattleTimestamp = Stopwatch.GetTimestamp();
        _pairReaction = true;
        FaceDirection(offsetX);
        return true;
    }

    internal void InteractWithPet(double offsetX, bool sparring)
    {
        if (sparring && TryPlayBattle(offsetX, sparring: true))
        {
            return;
        }
        FaceDirection(offsetX);
        _pairReaction = true;
        _player.React();
    }

    private void FaceDirection(double offsetX)
    {
        double facing = (offsetX < 0) != _player.MoveFacesLeft ? -1 : 1;
        if (offsetX == 0 || FacingTransform.ScaleX == facing ||
            !NativeMethods.GetWindowRect(_handle, out WindowBounds bounds))
        {
            return;
        }

        float x = GetFeet(bounds).X;
        FacingTransform.ScaleX = facing;
        MovePet(bounds, bounds.Left + (int)Math.Round(x - GetFeet(bounds).X), bounds.Top);
    }

    internal ActivityArea Activity { get; private set; } = new();
    internal bool IsWithinActivityArea => NativeMethods.GetWindowRect(_handle, out WindowBounds bounds) &&
        ContainsFeet(GetActivityArea(out _), GetFeet(bounds), _support);
    internal bool UsesFallbackActivityDisplay
    {
        get
        {
            GetActivityArea(out bool fallback);
            return fallback;
        }
    }

    internal void SetActivityArea(ActivityArea area)
    {
        EndDesktopActivity();
        BreakStack();
        EndScreenEdgeActivity(restore: true);
        Activity = area;
        PauseRoaming();
        DesktopStateChanged?.Invoke(this, EventArgs.Empty);
    }

    internal void ReturnToActivityArea()
    {
        if (!HasOutfit)
        {
            return;
        }

        new WindowInteropHelper(this).EnsureHandle();
        EndDesktopActivity(restore: false);
        BreakStack();
        EndScreenEdgeActivity(restore: false);
        if (ClearWindowPin() is not null)
        {
            RefreshRoaming();
        }
        ApplyPetVisibility();
        RecoverPlacement();
        Rectangle area = GetActivityArea(out _);
        if (NativeMethods.GetWindowRect(_handle, out WindowBounds bounds))
        {
            PointF feet = GetFeet(bounds);
            MoveFeetTo(Math.Clamp(feet.X, area.Left + 1, area.Right - 1),
                Math.Clamp(feet.Y, area.Top + 1, area.Bottom - 1));
        }
    }

    internal DesktopPosition? CaptureDesktopPosition()
    {
        if ((_beforeRace ?? _beforeStack ?? _beforeChase ?? _beforeFurnitureSeat) is { } beforeActivity)
        {
            return beforeActivity;
        }
        if (_windowPin is { } pin)
        {
            return pin.OriginalPosition;
        }
        if (_screenEdgeActivity is { } edge)
        {
            return edge.SavedPosition;
        }

        if (!NativeMethods.GetWindowRect(_handle, out WindowBounds bounds))
        {
            return null;
        }
        PointF feet = _yieldPosition is { } original
            ? new PointF((float)original.Feet.X, (float)original.Feet.Y) : GetFeet(bounds);
        Screen screen = Screen.FromPoint(Point.Round(feet));
        Rectangle work = WorkingArea(screen);
        return new DesktopPosition(screen.DeviceName,
            Math.Round(((double)feet.X - work.Left) / Math.Max(1, work.Width), 5),
            Math.Round(((double)feet.Y - work.Top) / Math.Max(1, work.Height), 5));
    }

    internal void RestoreDesktopPosition(DesktopPosition position)
    {
        EndDesktopActivity(restore: false);
        BreakStack();
        EndScreenEdgeActivity(restore: false);
        if (ClearWindowPin() is not null)
        {
            RefreshRoaming();
        }
        EndAutoYield(restore: false);
        Screen screen = Screen.AllScreens.FirstOrDefault(display => display.DeviceName == position.Display)
            ?? Screen.PrimaryScreen ?? Screen.FromPoint(Point.Empty);
        Rectangle work = WorkingArea(screen);
        new WindowInteropHelper(this).EnsureHandle();
        double x = work.Left + Math.Clamp(position.X, 0, 1) * work.Width;
        double y = work.Top + Math.Clamp(position.Y, 0, 1) * work.Height;
        MoveFeetTo(x, y);
        if (NativeMethods.GetWindowRect(_handle, out WindowBounds bounds))
        {
            // Keep the visible sprite inside the new work area even when window padding extends beyond it.
            var artwork = GetArtworkRect(bounds);
            double dx = Math.Clamp(artwork.Left, work.Left, Math.Max(work.Left, work.Right - artwork.Width)) - artwork.Left;
            double dy = Math.Clamp(artwork.Top, work.Top, Math.Max(work.Top, work.Bottom - artwork.Height)) - artwork.Top;
            MovePet(bounds, bounds.Left + (int)Math.Round(dx), bounds.Top + (int)Math.Round(dy));
        }
    }

    private static bool ContainsFeet(Rectangle area, PointF feet, DesktopSurface? support)
    {
        // Physics positions the window in whole pixels, so a grounded sprite can straddle the work-area edge.
        double y = support is { } surface && Math.Abs(feet.Y - surface.Top) <= 0.5 ? surface.Top : feet.Y;
        return feet.X >= area.Left && feet.X <= area.Right && y >= area.Top && y <= area.Bottom;
    }

    private Rectangle GetActivityArea(out bool fallback)
    {
        Screen? screen = Activity.Scope == ActivityScope.CurrentDisplay
            ? Screen.FromHandle(_handle)
            : Screen.AllScreens.FirstOrDefault(display => display.DeviceName == Activity.Display);
        fallback = screen is null;
        screen ??= Screen.PrimaryScreen ?? Screen.FromHandle(_handle);
        Rectangle area = WorkingArea(screen);
        if (Activity.Scope != ActivityScope.Corner)
        {
            return area;
        }

        int centerX = area.Left + area.Width / 2;
        int centerY = area.Top + area.Height / 2;
        bool right = Activity.Corner is ActivityCorner.TopRight or ActivityCorner.BottomRight;
        bool bottom = Activity.Corner is ActivityCorner.BottomLeft or ActivityCorner.BottomRight;
        return Rectangle.FromLTRB(right ? centerX : area.Left, bottom ? centerY : area.Top,
            right ? area.Right : centerX, bottom ? area.Bottom : centerY);
    }

    private static Rectangle WorkingArea(Screen screen) =>
        NativeMethods.GetWorkingArea(screen.Bounds.Location) ?? screen.WorkingArea;

    private PointF GetFeet(WindowBounds bounds)
    {
        var anchor = GetResizeAnchor();
        double padding = _effectPadding * NativeMethods.GetDpiForWindow(_handle) / 96.0;
        return new PointF((float)(bounds.Left + padding + (bounds.Width - 2 * padding) * anchor.X),
            (float)(bounds.Top + padding + (bounds.Height - 2 * padding) * anchor.Y));
    }

    private void MoveFeetTo(double x, double y)
    {
        PauseRoaming();
        ResetPhysicsPosition();
        _atPrimaryCorner = false;
        // Moving across monitors can resize the HWND. Reapply the anchor after the DPI change.
        for (int attempt = 0; attempt < 2 && NativeMethods.GetWindowRect(_handle, out WindowBounds bounds); attempt++)
        {
            PointF feet = GetFeet(bounds);
            MovePet(bounds, bounds.Left + (int)Math.Round(x - feet.X),
                bounds.Top + (int)Math.Round(y - feet.Y));
        }
        DesktopStateChanged?.Invoke(this, EventArgs.Empty);
    }
}
