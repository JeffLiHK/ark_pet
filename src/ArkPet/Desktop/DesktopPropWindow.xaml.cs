using System;
using System.Windows;
using System.Windows.Interop;
using DrawingPoint = System.Drawing.Point;
using Bounds = ArkPet.Windows.Desktop.NativeMethods.WindowBounds;

namespace ArkPet.Windows.Desktop;

internal enum TreatKind { Originium, Sanity, Snack }
internal enum FurnitureKind { Box, Chair }

public partial class DesktopPropWindow : Window
{
    private readonly IntPtr _handle;
    private bool _closed;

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
        (kind == FurnitureKind.Chair ? Chair : Box).Visibility = Visibility.Visible;
    }

    private DesktopPropWindow()
    {
        InitializeComponent();
        _handle = new WindowInteropHelper(this).EnsureHandle();
        NativeMethods.SetPassiveInput(_handle, passThrough: true);
        Closed += (_, _) => _closed = true;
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
