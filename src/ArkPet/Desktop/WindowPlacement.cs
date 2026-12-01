using System;
using System.Windows;
using System.Windows.Interop;
using Forms = System.Windows.Forms;

namespace ArkPet.Windows.Desktop;

internal static class WindowPlacement
{
    internal static void CenterInWorkingArea(Window window)
    {
        IntPtr handle = new WindowInteropHelper(window).Handle;
        IntPtr owner = window.Owner is { } ownerWindow ? new WindowInteropHelper(ownerWindow).Handle : IntPtr.Zero;
        Forms.Screen screen = owner != IntPtr.Zero
            ? Forms.Screen.FromHandle(owner)
            : Forms.Screen.FromPoint(Forms.Cursor.Position);
        var work = screen.WorkingArea;
        NativeMethods.MoveWindow(handle, work.Left, work.Top);
        uint dpi = NativeMethods.GetDpiForWindow(handle);
        double scale = dpi == 0 ? 1 : dpi / 96d;
        window.Width = Math.Min(window.Width, work.Width / scale);
        window.Height = Math.Min(window.Height, work.Height / scale);
        NativeMethods.MoveWindow(handle, work.Left + Math.Max(0, (work.Width - (int)(window.Width * scale)) / 2),
            work.Top + Math.Max(0, (work.Height - (int)(window.Height * scale)) / 2));
    }
}
