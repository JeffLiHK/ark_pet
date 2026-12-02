using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using ArkPet.Windows.Media;
using DrawingPoint = System.Drawing.Point;
using Bounds = ArkPet.Windows.Desktop.NativeMethods.WindowBounds;
using Screen = System.Windows.Forms.Screen;

namespace ArkPet.Windows.Desktop;

internal enum TreatKind { Originium, Sanity, Snack }
internal enum FurnitureKind { Box, Chair, Toilet }

public partial class DesktopPropWindow : Window
{
    private readonly IntPtr _handle;
    private bool _closed;
    private DispatcherTimer? _furnitureDragTimer;
    private FurniturePress? _furniturePress;
    private ContextMenu? _furnitureMenu;
    private MenuItem? _menuTitleItem;
    private MenuItem? _menuRestItem;
    private MenuItem? _menuFlipItem;
    private MenuItem? _menuScaleItem;

    internal bool IsDraggingFurniture => _furniturePress?.Moved == true;
    internal event Action<DrawingPoint, Screen>? FurnitureDropped;
    internal event Action? FurnitureClicked;
    internal event Action? FurnitureFlipRequested;
    internal event Action<int>? FurnitureScaleRequested;
    internal event Action? FurniturePickerRequested;
    internal event Action? FurnitureRemoveRequested;

    internal DesktopPropWindow(TreatKind kind) : this()
    {
        (kind switch
        {
            TreatKind.Originium => Originium,
            TreatKind.Sanity => Sanity,
            _ => Snack
        }).Visibility = Visibility.Visible;
    }

    internal DesktopPropWindow(
        FurnitureDefinition definition,
        string themeName,
        BitmapSource? sprite,
        int petSizePercent,
        int scalePercent,
        bool flipped) : this()
    {
        PropShadow.Visibility = Visibility.Collapsed;
        FurnitureRoot.Visibility = Visibility.Visible;
        InitializeFurnitureContextMenu();
        ApplyFurnitureAppearance(sprite, definition, themeName, petSizePercent, scalePercent, flipped);

        HwndSource.FromHwnd(_handle)?.AddHook(FurnitureWindowMessage);
        MouseLeftButtonDown += BeginFurnitureDrag;
        MouseLeftButtonUp += EndFurniturePress;
        Closed += (_, _) => StopFurnitureDrag();
    }

    private DesktopPropWindow()
    {
        InitializeComponent();
        _handle = new WindowInteropHelper(this).EnsureHandle();
        NativeMethods.SetPassiveInput(_handle, passThrough: true);
        Closed += (_, _) => _closed = true;
    }

    private void InitializeFurnitureContextMenu()
    {
        if (FindResource("FurnitureContextMenu") is not ContextMenu templateMenu)
        {
            return;
        }
        _furnitureMenu = templateMenu;
        _menuTitleItem = FindMenuItem(templateMenu, "MenuTitleItem");
        _menuRestItem = FindMenuItem(templateMenu, "MenuRestItem");
        _menuFlipItem = FindMenuItem(templateMenu, "MenuFlipItem");
        _menuScaleItem = FindMenuItem(templateMenu, "MenuScaleItem");
        ContextMenu = _furnitureMenu;
        ContextMenuService.SetIsEnabled(this, false);
    }

    private static MenuItem? FindMenuItem(ItemsControl parent, string name)
    {
        foreach (object? item in parent.Items)
        {
            if (item is MenuItem menuItem && menuItem.Name == name)
            {
                return menuItem;
            }
        }
        return null;
    }

    internal void ApplyFurnitureAppearance(
        BitmapSource? sprite,
        FurnitureDefinition definition,
        string themeName,
        int petSizePercent,
        int scalePercent,
        bool flipped)
    {
        Size size = definition.ComputeBaseSizeDip(petSizePercent, scalePercent);
        Width = size.Width;
        Height = size.Height;
        FurnitureFlipTransform.ScaleX = flipped ? -1 : 1;

        LegacyBox.Visibility = Visibility.Collapsed;
        LegacyChair.Visibility = Visibility.Collapsed;
        LegacyToilet.Visibility = Visibility.Collapsed;

        if (sprite is not null)
        {
            FurnitureFrame.Visibility = Visibility.Visible;
            FurnitureImage.Source = sprite;
            if (definition.IsFullBleed)
            {
                FurnitureFrame.CornerRadius = new CornerRadius(6);
                FurnitureFrame.BorderThickness = new Thickness(1);
                FurnitureFrame.BorderBrush = TryFindResource("UiLine") as Brush ?? Brushes.Gray;
                FurnitureFrame.Background = TryFindResource("UiSurface") as Brush ?? Brushes.Transparent;
                FurnitureImage.VerticalAlignment = VerticalAlignment.Center;
            }
            else
            {
                FurnitureFrame.CornerRadius = new CornerRadius(0);
                FurnitureFrame.BorderThickness = new Thickness(0);
                FurnitureFrame.BorderBrush = null;
                FurnitureFrame.Background = Brushes.Transparent;
                FurnitureImage.VerticalAlignment = VerticalAlignment.Bottom;
            }
        }
        else
        {
            FurnitureFrame.Visibility = Visibility.Collapsed;
            FurnitureImage.Source = null;
            if (FurnitureCatalog.TryToLegacyKind(definition.Id, out FurnitureKind legacy))
            {
                (legacy switch
                {
                    FurnitureKind.Chair => LegacyChair,
                    FurnitureKind.Toilet => LegacyToilet,
                    _ => LegacyBox
                }).Visibility = Visibility.Visible;
            }
            else
            {
                LegacyBox.Visibility = Visibility.Visible;
            }
        }

        if (_menuTitleItem is not null)
        {
            _menuTitleItem.Header = $"{definition.Name} · {themeName}";
        }
        if (_menuRestItem is not null)
        {
            if (definition.Interaction == FurnitureInteractionMode.Sit)
            {
                _menuRestItem.Header = "邀請小人坐下";
                _menuRestItem.Visibility = Visibility.Visible;
            }
            else if (definition.Interaction == FurnitureInteractionMode.Sleep)
            {
                _menuRestItem.Header = "邀請小人睡覺";
                _menuRestItem.Visibility = Visibility.Visible;
            }
            else
            {
                _menuRestItem.Visibility = Visibility.Collapsed;
            }
        }
        if (_menuFlipItem is not null)
        {
            _menuFlipItem.IsChecked = flipped;
        }
        if (_menuScaleItem is not null)
        {
            foreach (object? child in _menuScaleItem.Items)
            {
                if (child is MenuItem scaleItem && scaleItem.Tag is string tag && int.TryParse(tag, out int value))
                {
                    scaleItem.IsChecked = value == scalePercent;
                }
            }
        }
    }

    internal void SetFurnitureDragEnabled(bool enabled)
    {
        if (IsHitTestVisible == enabled)
        {
            return;
        }

        if (!enabled)
        {
            StopFurnitureDrag();
            if (_furnitureMenu is { IsOpen: true })
            {
                _furnitureMenu.IsOpen = false;
            }
        }
        IsHitTestVisible = enabled;
        ContextMenuService.SetIsEnabled(this, enabled);
        NativeMethods.SetPassiveInput(_handle, passThrough: !enabled);
    }

    private void MenuRestClick(object sender, RoutedEventArgs e) => FurnitureClicked?.Invoke();

    private void MenuFlipClick(object sender, RoutedEventArgs e) => FurnitureFlipRequested?.Invoke();

    private void MenuScaleClick(object sender, RoutedEventArgs e)
    {
        if (sender is MenuItem { Tag: string tag } && int.TryParse(tag, out int scale))
        {
            FurnitureScaleRequested?.Invoke(scale);
        }
    }

    private void MenuAddFurnitureClick(object sender, RoutedEventArgs e) => FurniturePickerRequested?.Invoke();

    private void MenuRemoveClick(object sender, RoutedEventArgs e) => FurnitureRemoveRequested?.Invoke();

    private static IntPtr FurnitureWindowMessage(IntPtr hwnd, int message, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (message == NativeMethods.MouseActivate)
        {
            handled = true;
            return NativeMethods.NoActivate;
        }
        return IntPtr.Zero;
    }

    private void BeginFurnitureDrag(object sender, MouseButtonEventArgs e)
    {
        if (_furniturePress is not null || !NativeMethods.GetCursorPos(out DrawingPoint cursor) ||
            !NativeMethods.GetWindowRect(_handle, out Bounds bounds) || bounds.Width <= 0 || bounds.Height <= 0)
        {
            return;
        }

        uint dpi = NativeMethods.GetDpiForWindow(_handle);
        int button = NativeMethods.GetSystemMetrics(NativeMethods.SwapButton) == 0
            ? NativeMethods.LeftButton : NativeMethods.RightButton;
        _furniturePress = new FurniturePress(cursor, button,
            (double)(cursor.X - bounds.Left) / bounds.Width, (double)(cursor.Y - bounds.Top) / bounds.Height,
            NativeMethods.GetSystemMetricsForDpi(NativeMethods.DragWidth, dpi),
            NativeMethods.GetSystemMetricsForDpi(NativeMethods.DragHeight, dpi));

        // A non-activating window can track the press even after the pointer moves outside its artwork.
        if (_furnitureDragTimer is null)
        {
            _furnitureDragTimer = new DispatcherTimer(DispatcherPriority.Input, Dispatcher)
            {
                Interval = TimeSpan.FromMilliseconds(16)
            };
            _furnitureDragTimer.Tick += (_, _) => PollFurnitureDrag();
        }
        _furnitureDragTimer.Start();
        e.Handled = true;
    }

    private void PollFurnitureDrag()
    {
        if (_furniturePress is not { } press || !NativeMethods.GetCursorPos(out DrawingPoint cursor))
        {
            StopFurnitureDrag();
            return;
        }

        if (NativeMethods.GetAsyncKeyState(press.Button) >= 0)
        {
            CompleteFurnitureDrag(press, cursor);
            return;
        }

        press.Moved |= press.IsBeyondThreshold(cursor);
        if (!press.Moved)
        {
            return;
        }

        press.LastCursor = cursor;
        // Reapply the grab point if the new monitor has resized the window.
        for (int attempt = 0; attempt < 2 && NativeMethods.GetWindowRect(_handle, out Bounds bounds); attempt++)
        {
            int x = cursor.X - (int)Math.Round(bounds.Width * press.GrabX);
            int y = cursor.Y - (int)Math.Round(bounds.Height * press.GrabY);
            if (x == bounds.Left && y == bounds.Top)
            {
                break;
            }
            NativeMethods.MoveWindow(_handle, x, y, deferErase: true);
        }
    }

    private void EndFurniturePress(object sender, MouseButtonEventArgs e)
    {
        if (_furniturePress is { } press && NativeMethods.GetCursorPos(out DrawingPoint cursor))
        {
            CompleteFurnitureDrag(press, cursor);
            e.Handled = true;
        }
    }

    private void CompleteFurnitureDrag(FurniturePress press, DrawingPoint cursor)
    {
        StopFurnitureDrag();
        if (!press.Moved)
        {
            if (!press.IsBeyondThreshold(cursor) && NativeMethods.WindowFromPoint(cursor) == _handle)
            {
                FurnitureClicked?.Invoke();
            }
            return;
        }

        if (!NativeMethods.GetWindowRect(_handle, out Bounds bounds))
        {
            return;
        }

        Screen screen = Screen.FromPoint(press.LastCursor);
        var work = screen.WorkingArea;
        int width = Math.Min(bounds.Width, work.Width);
        int halfWidth = width / 2;
        var feet = new DrawingPoint(
            Math.Clamp(bounds.Left + bounds.Width / 2, work.Left + halfWidth, work.Right - (width - halfWidth)),
            Math.Clamp(bounds.Bottom, work.Top + Math.Min(bounds.Height, work.Height), work.Bottom));
        FurnitureDropped?.Invoke(feet, screen);
    }

    private void StopFurnitureDrag()
    {
        _furnitureDragTimer?.Stop();
        _furniturePress = null;
    }

    private sealed record FurniturePress(DrawingPoint Start, int Button, double GrabX, double GrabY,
        int DragWidth, int DragHeight)
    {
        internal bool Moved { get; set; }
        internal DrawingPoint LastCursor { get; set; }

        internal bool IsBeyondThreshold(DrawingPoint cursor) =>
            Math.Abs(cursor.X - Start.X) >= DragWidth || Math.Abs(cursor.Y - Start.Y) >= DragHeight;
    }

    internal void PlaceBeside(DrawingPoint cursor, System.Drawing.Rectangle display)
    {
        if (NativeMethods.GetWindowRect(_handle, out Bounds bounds))
        {
            int offset = (int)Math.Round(12 * NativeMethods.GetDpiForWindow(_handle) / 96.0);
            int left = cursor.X + offset + bounds.Width <= display.Right
                ? cursor.X + offset : cursor.X - offset - bounds.Width;
            int top = cursor.Y + offset + bounds.Height <= display.Bottom
                ? cursor.Y + offset : cursor.Y - offset - bounds.Height;
            left = Math.Max(display.Left, left);
            top = Math.Max(display.Top, top);
            if (left != bounds.Left || top != bounds.Top)
            {
                NativeMethods.MoveWindow(_handle, left, top, deferErase: true);
            }
        }
    }

    internal void Dismiss()
    {
        if (!_closed)
        {
            Close();
        }
    }

    internal void Place(DrawingPoint feet)
    {
        for (int attempt = 0; attempt < 2 && NativeMethods.GetWindowRect(_handle, out Bounds bounds); attempt++)
        {
            int x = feet.X - bounds.Width / 2;
            int y = feet.Y - bounds.Height;
            if (x == bounds.Left && y == bounds.Top)
            {
                break;
            }
            NativeMethods.MoveWindow(_handle, x, y, deferErase: true);
        }
    }
}
