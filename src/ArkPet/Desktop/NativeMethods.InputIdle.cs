using System;
using System.Runtime.InteropServices;

namespace ArkPet.Windows.Desktop;

internal static partial class NativeMethods
{
    internal static bool TryGetLastInput(out uint lastInput, out uint elapsed)
    {
        var state = new LastInputInfo { Size = (uint)Marshal.SizeOf<LastInputInfo>() };
        bool available = GetLastInputInfo(ref state);
        lastInput = state.Time;
        elapsed = unchecked((uint)Environment.TickCount - lastInput);
        return available && elapsed < int.MaxValue;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct LastInputInfo
    {
        internal uint Size;
        internal uint Time;
    }

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetLastInputInfo(ref LastInputInfo state);
}
