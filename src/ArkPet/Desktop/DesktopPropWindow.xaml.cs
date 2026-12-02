using System;
using System.Windows;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Threading;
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

    internal bool IsDraggingFurniture => _furniturePress?.Moved == true;
    internal event Action<DrawingPoint, Screen>? FurnitureDropped;
    internal event Action? FurnitureClicked;

    internal DesktopPropWindow(TreatKind kind) : this()
    {
        (kind switch
        {
            TreatKind.Originium => Originium,
            TreatKind.Sanity => Sanity,
            _ => Snack
        }).Visibility = Visibility.Visible;
    }

    internal DesktopPropWindow(FurnitureKind kind) : this()
    {
        Width = 44;
        Height = 44;
        PropShadow.Visibility = Visibility.Collapsed;
        (kind switch
        {
            FurnitureKind.Chair => Chair,
            FurnitureKind.Toilet => Toilet,
            _ => Box
        }).Visibility = Visibility.Visible;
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

    internal void SetFurnitureDragEnabled(bool enabled)
    {
        if (IsHitTestVisible == enabled)
        {
            return;
        }

        if (!enabled)
        {
            StopFurnitureDrag();
        }
        IsHitTestVisible = enabled;
        NativeMethods.SetPassiveInput(_handle, passThrough: !enabled);
    }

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
