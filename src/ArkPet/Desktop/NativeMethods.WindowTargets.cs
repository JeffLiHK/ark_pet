using System;
using System.Collections.Generic;
using System.Drawing;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace ArkPet.Windows.Desktop;

internal static partial class NativeMethods
{
    internal readonly record struct WindowIdentity(IntPtr Handle, uint Process, uint Thread, uint ClassAtom,
        long? ProcessStarted);

    internal readonly record struct WindowSnapshot(WindowIdentity Identity, Rectangle Bounds);

    internal static IEnumerable<(WindowSnapshot Window, string Title)> GetPinTargets()
    {
        foreach (DesktopWindow window in GetDesktopWindows())
        {
            if (window.Kind != DesktopSurfaceKind.Window || ReadWindowIdentity(window.Handle) is not { } identity ||
                !TryReadWindowSnapshot(identity, out WindowSnapshot? snapshot) || snapshot is null)
            {
                continue;
            }

            var title = new StringBuilder(256);
            if (GetWindowTextW(window.Handle, title, title.Capacity) > 0 &&
                !string.IsNullOrWhiteSpace(title.ToString()))
            {
                yield return (snapshot.Value, title.ToString().Trim());
            }
        }
    }

    internal static WindowSnapshot? GetForegroundSnapshot()
    {
        IntPtr handle = GetForegroundWindow();
        if (ReadWindowIdentity(handle) is not { } identity ||
            (GetWindowLongW(handle, ExtendedStyle) & (ToolWindowStyle | NoActivateStyle | TransparentStyle)) != 0)
        {
            return null;
        }

        var className = new StringBuilder(256);
        if (GetClassNameW(handle, className, className.Capacity) == 0 ||
            className.ToString() is "Progman" or "WorkerW" or "Shell_TrayWnd" or "Shell_SecondaryTrayWnd")
        {
            return null;
        }

        return TryReadWindowSnapshot(identity, out var snapshot) ? snapshot : null;
    }

    // A valid HWND with no snapshot is currently unavailable, including on another virtual desktop.
    internal static bool TryReadWindowSnapshot(WindowIdentity identity, out WindowSnapshot? snapshot)
    {
        snapshot = null;
        if (ReadWindowIdentity(identity.Handle) is not { } current ||
            current.Process != identity.Process || current.Thread != identity.Thread || current.ClassAtom != identity.ClassAtom ||
            (identity.ProcessStarted.HasValue && current.ProcessStarted.HasValue && current.ProcessStarted != identity.ProcessStarted))
        {
            return false;
        }

        IntPtr handle = identity.Handle;
        if (IsWindowVisible(handle) && !IsIconic(handle) &&
            !(DwmGetWindowAttribute(handle, Cloaked, out int cloaked, sizeof(int)) == 0 && cloaked != 0) &&
            TryGetFrameBounds(handle, out WindowBounds bounds) && bounds.Width > 0 && bounds.Height > 0)
        {
            snapshot = new WindowSnapshot(identity, bounds.ToRectangle());
        }

        return true;
    }

    private static WindowIdentity? ReadWindowIdentity(IntPtr handle)
    {
        uint thread = GetWindowThreadProcessId(handle, out uint process);
        if (thread == 0 || process == 0 || process == Environment.ProcessId)
        {
            return null;
        }

        const int classAtom = -32;
        const uint processQueryLimitedInformation = 0x1000;
        using SafeProcessHandle processHandle = OpenProcess(processQueryLimitedInformation, false, process);
        long? started = !processHandle.IsInvalid && GetProcessTimes(processHandle, out long created, out _, out _, out _)
            ? created : null;
        return new WindowIdentity(handle, process, thread, GetClassLongW(handle, classAtom), started);
    }

    internal sealed class WindowEventSubscription : IDisposable
    {
        private const uint MinimizeStart = 0x0016;
        private const uint MinimizeEnd = 0x0017;
        private const uint Destroy = 0x8001;
        private const uint Hide = 0x8003;
        private const uint LocationChanged = 0x800B;
        private const uint CloakedEvent = 0x8017;
        private const uint UncloakedEvent = 0x8018;
        private const uint SkipOwnProcess = 0x0002;

        private readonly IntPtr[] _hooks;
        private readonly WinEventCallback _callback;

        internal WindowEventSubscription(WindowIdentity window, Action<bool> onChanged)
        {
            _callback = (_, eventType, handle, objectId, childId, _, _) =>
            {
                if (handle == window.Handle && objectId == 0 && childId == 0)
                {
                    onChanged(eventType == Destroy);
                }
            };
            _hooks =
            [
                Register(MinimizeStart, MinimizeEnd),
                Register(Destroy, Hide),
                Register(LocationChanged, LocationChanged),
                Register(CloakedEvent, UncloakedEvent)
            ];

            // The out-of-context callback runs on the message-loop thread that registered it.
            IntPtr Register(uint first, uint last) =>
                SetWinEventHook(first, last, IntPtr.Zero, _callback, window.Process, 0, SkipOwnProcess);
        }

        public void Dispose()
        {
            foreach (IntPtr hook in _hooks)
            {
                if (hook != IntPtr.Zero)
                {
                    UnhookWinEvent(hook);
                }
            }
            GC.KeepAlive(_callback);
        }
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern int GetWindowTextW(IntPtr handle, StringBuilder caption, int maxCount);

    [DllImport("user32.dll")]
    private static extern uint GetClassLongW(IntPtr handle, int index);

    [DllImport("kernel32.dll")]
    private static extern SafeProcessHandle OpenProcess(uint access, [MarshalAs(UnmanagedType.Bool)] bool inherit, uint processId);

    [DllImport("kernel32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetProcessTimes(SafeProcessHandle handle, out long creationTime, out long exitTime,
        out long kernelTime, out long userTime);

    private delegate void WinEventCallback(IntPtr hook, uint eventType, IntPtr window, int objectId, int childId,
        uint eventThread, uint eventTime);

    [DllImport("user32.dll")]
    private static extern IntPtr SetWinEventHook(uint first, uint last, IntPtr module, WinEventCallback callback,
        uint process, uint thread, uint flags);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool UnhookWinEvent(IntPtr hook);
}
