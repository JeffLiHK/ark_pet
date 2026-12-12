using System;
using System.Drawing;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using Screen = System.Windows.Forms.Screen;
using WindowBounds = ArkPet.Windows.Desktop.NativeMethods.WindowBounds;
using WindowSnapshot = ArkPet.Windows.Desktop.NativeMethods.WindowSnapshot;

namespace ArkPet.Windows.Desktop;

public partial class PetWindow
{
    private WindowPin? _windowPin;
    internal bool IsPinned => _windowPin is not null;
    private bool PinHidesPet => _windowPin is { Bounds: null };

    internal void PopulatePinTargets(MenuItem menu)
    {
        menu.Items.Clear();
        if (IsPinned)
        {
            var remove = new MenuItem { Header = "解除釘選" };
            remove.Click += (_, _) => ReleaseWindowPin();
            menu.Items.Add(remove);
            menu.Items.Add(new Separator());
        }

        bool foundTarget = false;
        foreach (var (window, title) in NativeMethods.GetPinTargets())
        {
            foundTarget = true;
            var item = new MenuItem
            {
                Header = new TextBlock { Text = title, MaxWidth = 380, TextTrimming = TextTrimming.CharacterEllipsis },
                ToolTip = title
            };
            item.Click += (_, _) => PinToWindow(window);
            menu.Items.Add(item);
        }

        if (!foundTarget)
        {
            menu.Items.Add(new MenuItem { Header = "沒有可釘選的視窗", IsEnabled = false });
        }
    }

    internal void ConfigurePinMenu(MenuItem menu)
    {
        // A submenu needs an item before WPF will open it.
        menu.Items.Add(new MenuItem { Header = "正在尋找視窗", IsEnabled = false });
        menu.SubmenuOpened += (_, _) => PopulatePinTargets(menu);
    }

    private void PinToWindow(WindowSnapshot target)
    {
        EndDesktopActivity();
        BreakStack();
        if (!HasOutfit || !NativeMethods.TryReadWindowSnapshot(target.Identity, out var snapshot) || snapshot is null)
        {
            return;
        }

        var bounds = snapshot.Value.Bounds;
        var originalPosition = CaptureDesktopPosition();
        EndScreenEdgeActivity(restore: true);
        double fraction = DesktopFeet is { } feet
            ? Math.Clamp((feet.X - bounds.Left) / bounds.Width, 0.15, 0.85)
            : 0.5;
        EndAutoYield(restore: false);
        ClearWindowPin();
        var pin = new WindowPin(target.Identity, fraction, originalPosition) { Bounds = bounds };
        _windowPin = pin;
        pin.Events = new NativeMethods.WindowEventSubscription(pin.Target, destroyed => QueuePinCheck(pin, destroyed));
        // Periodic validation covers missed shell notifications and windows whose owners fail to raise WinEvents.
        pin.Poll = new DispatcherTimer(TimeSpan.FromMilliseconds(500), DispatcherPriority.Background,
            (_, _) => UpdateWindowPin(pin), Dispatcher);
        StopGesture();
        RefreshRoaming();
        ResetPhysicsPosition();
        _atPrimaryCorner = false;
        ApplyPinnedPlacement();
        ApplyPetVisibility();
        DesktopStateChanged?.Invoke(this, EventArgs.Empty);
    }

    private void QueuePinCheck(WindowPin pin, bool destroyed)
    {
        pin.Destroyed |= destroyed;
        if (pin.CheckQueued)
        {
            return;
        }

        pin.CheckQueued = true;
        Dispatcher.InvokeAsync(() =>
        {
            pin.CheckQueued = false;
            UpdateWindowPin(pin);
        }, DispatcherPriority.Background);
    }

    private void UpdateWindowPin(WindowPin pin)
    {
        if (!ReferenceEquals(_windowPin, pin))
        {
            return;
        }

        if (pin.Destroyed || !NativeMethods.TryReadWindowSnapshot(pin.Target, out var snapshot))
        {
            ReleaseWindowPin();
            return;
        }

        bool wasUnavailable = PinHidesPet;
        pin.Bounds = snapshot?.Bounds;
        ApplyPinnedPlacement();
        if (wasUnavailable != PinHidesPet)
        {
            ApplyPetVisibility();
            DesktopStateChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    private void ApplyPinnedPlacement()
    {
        if (_windowPin is not { Bounds: { } target } pin || ScenarioHidden || !WantsVisible || _movement.IsDragging)
        {
            return;
        }

        double x = target.Left + target.Width * pin.Fraction;
        var screen = Screen.FromPoint(new System.Drawing.Point((int)Math.Round(x), target.Top)).Bounds;
        for (int pass = 0; pass < 2 && NativeMethods.GetWindowRect(_handle, out WindowBounds bounds); pass++)
        {
            var artwork = GetArtworkRect(bounds);
            var feet = GetFeet(bounds);
            double safeX = Math.Clamp(x, screen.Left + Math.Max(0, feet.X - artwork.Left),
                Math.Max(screen.Left + Math.Max(0, feet.X - artwork.Left), screen.Right - Math.Max(0, artwork.Right - feet.X)));
            double safeY = Math.Clamp(target.Top, Math.Min(screen.Bottom, screen.Top + artwork.Height), screen.Bottom);
            MovePet(bounds, bounds.Left + (int)Math.Round(safeX - feet.X),
                bounds.Top + (int)Math.Round(safeY - artwork.Bottom));
        }
    }

    private void ReleaseWindowPin()
    {
        bool restorePosition = PinHidesPet;
        if (ClearWindowPin() is not { } pin)
        {
            return;
        }

        if (restorePosition && pin.OriginalPosition is { } originalPosition)
        {
            RestoreDesktopPosition(originalPosition);
        }
        RefreshRoaming();
        ApplyPetVisibility();
        DesktopStateChanged?.Invoke(this, EventArgs.Empty);
    }

    private WindowPin? ClearWindowPin()
    {
        WindowPin? pin = _windowPin;
        _windowPin = null;
        pin?.Events?.Dispose();
        pin?.Poll?.Stop();
        return pin;
    }

    private sealed record WindowPin(NativeMethods.WindowIdentity Target, double Fraction, DesktopPosition? OriginalPosition)
    {
        internal NativeMethods.WindowEventSubscription? Events { get; set; }
        internal DispatcherTimer? Poll { get; set; }
        internal Rectangle? Bounds { get; set; }
        internal bool CheckQueued { get; set; }
        internal bool Destroyed { get; set; }
    }
}
