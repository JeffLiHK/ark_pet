using System;
using System.Windows;
using System.Windows.Interop;
using DrawingPoint = System.Drawing.Point;
using Bounds = ArkPet.Windows.Desktop.NativeMethods.WindowBounds;

namespace ArkPet.Windows.Desktop;

internal enum TreatKind { Originium, Sanity, Snack }

public partial class DesktopPropWindow : Window
{
    private readonly IntPtr _handle;
    private bool _closed;

    internal DesktopPropWindow(TreatKind kind)
    {
        InitializeComponent();
        (kind switch
        {
            TreatKind.Originium => Originium,
            TreatKind.Sanity => Sanity,
            _ => Snack
        }).Visibility = Visibility.Visible;
        _handle = new WindowInteropHelper(this).EnsureHandle();
        NativeMethods.SetPassiveInput(_handle, passThrough: true);
        Closed += (_, _) => _closed = true;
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
