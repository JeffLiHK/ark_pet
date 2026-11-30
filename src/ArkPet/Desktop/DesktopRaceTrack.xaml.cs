using System.Collections.Generic;
using System.Drawing;
using System.Windows;
using System.Windows.Interop;

namespace ArkPet.Windows.Desktop;

internal partial class DesktopRaceTrack : Window
{
    private bool _closed;

    internal static double DisplayScale(Rectangle work)
    {
        // A hidden per-monitor HWND supplies the target display's DPI before the pets are moved.
        using var probe = new HwndSource(new HwndSourceParameters("ArkPet DPI")
        {
            PositionX = work.Left + work.Width / 2,
            PositionY = work.Top + work.Height / 2,
            Width = 1,
            Height = 1,
            WindowStyle = unchecked((int)0x80000000) // WS_POPUP without WS_VISIBLE
        });
        uint dpi = NativeMethods.GetDpiForWindow(probe.Handle);
        return dpi == 0 ? 1 : dpi / 96.0;
    }

    internal DesktopRaceTrack(IEnumerable<string> labels, double width, double height, int x, int y)
    {
        InitializeComponent();
        Lanes.ItemsSource = labels;
        Width = width;
        Height = height;
        var handle = new WindowInteropHelper(this).EnsureHandle();
        NativeMethods.SetPassiveInput(handle, passThrough: true);
        NativeMethods.MoveWindow(handle, x, y);
        Loaded += (_, _) => NativeMethods.MoveWindow(handle, x, y);
        Closed += (_, _) => _closed = true;
    }

    internal void SetCountdown(string text)
    {
        if (Countdown.Text != text)
        {
            Countdown.Text = text;
        }
    }

    internal void Dismiss()
    {
        if (!_closed)
        {
            Close();
        }
    }
}
