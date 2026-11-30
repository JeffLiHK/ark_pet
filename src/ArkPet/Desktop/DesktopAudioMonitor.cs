using System;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;

namespace ArkPet.Windows.Desktop;

internal sealed class DesktopAudioMonitor : IDisposable
{
    private static readonly TimeSpan DevicePollInterval = TimeSpan.FromMilliseconds(500);
    private static readonly TimeSpan PeakPollInterval = TimeSpan.FromMilliseconds(40);
    private readonly CancellationTokenSource _stop = new();
    private readonly Task _worker;
    private bool _captureActive;
    private float _playbackPeak;

    internal DesktopAudioMonitor(bool watchCapture, bool watchPlayback)
    {
        WatchCapture = watchCapture;
        WatchPlayback = watchPlayback;
        CancellationToken token = _stop.Token;
        _worker = Task.Run(() => WatchAsync(token));
    }

    internal bool WatchCapture { get; }
    internal bool WatchPlayback { get; }
    internal bool CaptureActive => Volatile.Read(ref _captureActive);
    internal float PlaybackPeak => Volatile.Read(ref _playbackPeak);

    private async Task WatchAsync(CancellationToken token)
    {
        using var native = new AudioEndpoints();
        using var timer = new PeriodicTimer(WatchPlayback ? PeakPollInterval : DevicePollInterval);
        var clock = Stopwatch.StartNew();
        TimeSpan nextDevicePoll = TimeSpan.Zero;
        try
        {
            do
            {
                TimeSpan now = clock.Elapsed;
                if (now >= nextDevicePoll)
                {
                    nextDevicePoll = now + DevicePollInterval;
                    if (WatchCapture)
                    {
                        Volatile.Write(ref _captureActive, native.HasActiveCaptureSession());
                    }
                    if (WatchPlayback)
                    {
                        native.RefreshPlaybackMeter();
                    }
                }

                if (WatchPlayback)
                {
                    Volatile.Write(ref _playbackPeak, native.ReadPlaybackPeak());
                }
            }
            while (await timer.WaitForNextTickAsync(token).ConfigureAwait(false));
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
        }
        finally
        {
            Volatile.Write(ref _captureActive, false);
            Volatile.Write(ref _playbackPeak, 0);
        }
    }

    public void Dispose()
    {
        _stop.Cancel();
        _ = _worker.ContinueWith(worker =>
        {
            _stop.Dispose();
            if (worker.Exception is { } error)
            {
                Trace.TraceWarning("Desktop audio monitoring stopped: {0}", error.GetBaseException().Message);
            }
        }, CancellationToken.None, TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
    }

    private sealed class AudioEndpoints : IDisposable
    {
        private const uint ActiveDevice = 1;
        private const int ActiveSession = 1;
        private const uint AllContexts = 23;
        private IMMDeviceEnumerator? _devices;
        private IAudioMeterInformation? _playbackMeter;
        private string? _playbackDeviceId;

        private IMMDeviceEnumerator Devices => _devices ??= (IMMDeviceEnumerator)new MMDeviceEnumerator();

        internal bool HasActiveCaptureSession()
        {
            IMMDeviceCollection? collection = null;
            try
            {
                Devices.EnumAudioEndpoints(DataFlow.Capture, ActiveDevice, out collection);
                collection.GetCount(out uint count);
                for (uint index = 0; index < count; index++)
                {
                    if (HasActiveCaptureSession(collection, index))
                    {
                        return true;
                    }
                }
            }
            catch (Exception error) when (IsUnavailable(error))
            {
            }
            finally
            {
                Release(collection);
            }

            return false;
        }

        private static bool HasActiveCaptureSession(IMMDeviceCollection collection, uint index)
        {
            IMMDevice? endpoint = null;
            object? manager = null;
            IAudioSessionEnumerator? sessions = null;
            try
            {
                collection.Item(index, out endpoint);
                Guid interfaceId = typeof(IAudioSessionManager2).GUID;
                endpoint.Activate(in interfaceId, AllContexts, IntPtr.Zero, out manager);
                ((IAudioSessionManager2)manager).GetSessionEnumerator(out sessions);
                sessions.GetCount(out int count);
                for (int sessionIndex = 0; sessionIndex < count; sessionIndex++)
                {
                    IAudioSessionControl? session = null;
                    try
                    {
                        sessions.GetSession(sessionIndex, out session);
                        session.GetState(out int state);
                        if (state == ActiveSession)
                        {
                            return true;
                        }
                    }
                    catch (COMException)
                    {
                        // A session can end between enumeration and the state query.
                    }
                    finally
                    {
                        Release(session);
                    }
                }
            }
            catch (Exception error) when (IsUnavailable(error))
            {
                // Continue checking other active capture devices after a disconnect.
            }
            finally
            {
                Release(sessions);
                Release(manager);
                Release(endpoint);
            }

            return false;
        }

        internal void RefreshPlaybackMeter()
        {
            IMMDevice? endpoint = null;
            object? meter = null;
            try
            {
                Devices.GetDefaultAudioEndpoint(DataFlow.Render, Role.Multimedia, out endpoint);
                endpoint.GetId(out string id);
                if (_playbackDeviceId == id && _playbackMeter is not null)
                {
                    return;
                }

                ReleaseMeter();
                Guid interfaceId = typeof(IAudioMeterInformation).GUID;
                endpoint.Activate(in interfaceId, AllContexts, IntPtr.Zero, out meter);
                _playbackMeter = (IAudioMeterInformation)meter;
                _playbackDeviceId = id;
                meter = null;
            }
            catch (Exception error) when (IsUnavailable(error))
            {
                ReleaseMeter();
            }
            finally
            {
                Release(meter);
                Release(endpoint);
            }
        }

        internal float ReadPlaybackPeak()
        {
            if (_playbackMeter is null)
            {
                return 0;
            }

            try
            {
                _playbackMeter.GetPeakValue(out float peak);
                return float.IsFinite(peak) ? peak : 0;
            }
            catch (COMException)
            {
                ReleaseMeter();
                return 0;
            }
        }

        private void ReleaseMeter()
        {
            Release(_playbackMeter);
            _playbackMeter = null;
            _playbackDeviceId = null;
        }

        public void Dispose()
        {
            ReleaseMeter();
            Release(_devices);
        }

        private static bool IsUnavailable(Exception error) => error is COMException or InvalidCastException;

        private static void Release(object? value)
        {
            if (value is not null)
            {
                Marshal.ReleaseComObject(value);
            }
        }
    }

    private enum DataFlow { Render, Capture }
    private enum Role { Console, Multimedia }

    [ComImport, Guid("BCDE0395-E52F-467C-8E3D-C4579291692E")]
    private class MMDeviceEnumerator { }

    [ComImport, Guid("A95664D2-9614-4F35-A746-DE8DB63617E6"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IMMDeviceEnumerator
    {
        void EnumAudioEndpoints(DataFlow flow, uint stateMask, out IMMDeviceCollection devices);
        void GetDefaultAudioEndpoint(DataFlow flow, Role role, out IMMDevice endpoint);
    }

    [ComImport, Guid("0BD7A1BE-7A1A-44DB-8397-CC5392387B5E"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IMMDeviceCollection
    {
        void GetCount(out uint deviceCount);
        void Item(uint index, out IMMDevice device);
    }

    [ComImport, Guid("D666063F-1587-4E43-81F1-B948E807363F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IMMDevice
    {
        void Activate(in Guid interfaceId, uint context, IntPtr activation, [MarshalAs(UnmanagedType.IUnknown)] out object instance);
        void OpenPropertyStore(uint access, out IntPtr properties);
        void GetId([MarshalAs(UnmanagedType.LPWStr)] out string id);
    }

    [ComImport, Guid("77AA99A0-1BD6-484F-8BC7-2C654C9A9B6F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IAudioSessionManager2
    {
        void GetAudioSessionControl(IntPtr sessionId, uint flags, out IAudioSessionControl session);
        void GetSimpleAudioVolume(IntPtr sessionId, uint flags, out IntPtr volume);
        void GetSessionEnumerator(out IAudioSessionEnumerator sessions);
    }

    [ComImport, Guid("E2F5BB11-0570-40CA-ACDD-3AA01277DEE8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IAudioSessionEnumerator
    {
        void GetCount(out int count);
        void GetSession(int index, out IAudioSessionControl session);
    }

    [ComImport, Guid("F4B1A599-7266-4319-A8CA-E70ACB11E8CD"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IAudioSessionControl
    {
        void GetState(out int state);
    }

    [ComImport, Guid("C02216F6-8C67-4B5B-9D00-D008E73E0064"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IAudioMeterInformation
    {
        void GetPeakValue(out float peak);
    }
}
