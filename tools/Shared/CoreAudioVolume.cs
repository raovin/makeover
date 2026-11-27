using System.Runtime.InteropServices;

namespace MacMakeover.Shell;

// Master-volume control over Core Audio (IAudioEndpointVolume) shared by MenuHost and MenuBar
// so audio changes work regardless of the foreground window's elevation or message loop.
internal static class CoreAudioVolume
{
    private static readonly object Gate = new();
    private static IAudioEndpointVolume? _endpoint;

    public static float? GetMasterVolume(Action<string>? log = null)
    {
        lock (Gate)
        {
            try
            {
                // The default output can change while a resident process stays alive.
                ReleaseEndpointLocked();
                Marshal.ThrowExceptionForHR(EndpointLocked().GetMasterVolumeLevelScalar(out var level));
                return level;
            }
            catch (Exception ex)
            {
                log?.Invoke("Volume read failed: " + ex.Message);
                ReleaseEndpointLocked();
                return null;
            }
        }
    }

    public static void SetMasterVolume(float level, Action<string>? log = null)
    {
        level = Math.Clamp(level, 0f, 1f);
        lock (Gate)
        {
            try
            {
                var context = Guid.Empty;
                Marshal.ThrowExceptionForHR(EndpointLocked().SetMasterVolumeLevelScalar(level, ref context));
            }
            catch (Exception first)
            {
                ReleaseEndpointLocked();
                try
                {
                    var context = Guid.Empty;
                    Marshal.ThrowExceptionForHR(EndpointLocked().SetMasterVolumeLevelScalar(level, ref context));
                }
                catch (Exception retry)
                {
                    log?.Invoke($"Volume write failed at {level:P0}: {first.Message}; retry: {retry.Message}");
                    ReleaseEndpointLocked();
                }
            }
        }
    }

    public static void AdjustMasterVolume(float delta, Action<string>? log = null)
    {
        if (Math.Abs(delta) < 0.0001f) return;
        lock (Gate)
        {
            try
            {
                ReleaseEndpointLocked();
                var endpoint = EndpointLocked();
                Marshal.ThrowExceptionForHR(endpoint.GetMasterVolumeLevelScalar(out var current));
                var next = Math.Clamp(current + delta, 0f, 1f);
                var context = Guid.Empty;
                Marshal.ThrowExceptionForHR(endpoint.SetMasterVolumeLevelScalar(next, ref context));
            }
            catch (Exception ex)
            {
                log?.Invoke("Volume step failed: " + ex.Message);
                ReleaseEndpointLocked();
            }
        }
    }

    private static IAudioEndpointVolume EndpointLocked()
    {
        if (_endpoint is not null) return _endpoint;
        var enumerator = (IMMDeviceEnumerator)new MMDeviceEnumeratorComObject();
        try
        {
            Marshal.ThrowExceptionForHR(enumerator.GetDefaultAudioEndpoint(0, 1, out var device)); // eRender, eMultimedia
            try
            {
                var iid = typeof(IAudioEndpointVolume).GUID;
                Marshal.ThrowExceptionForHR(device.Activate(ref iid, 23, IntPtr.Zero, out var obj)); // CLSCTX_ALL
                _endpoint = (IAudioEndpointVolume)obj;
                return _endpoint;
            }
            finally
            {
                Marshal.FinalReleaseComObject(device);
            }
        }
        finally
        {
            Marshal.FinalReleaseComObject(enumerator);
        }
    }

    private static void ReleaseEndpointLocked()
    {
        if (_endpoint is null) return;
        try
        {
            Marshal.FinalReleaseComObject(_endpoint);
        }
        catch
        {
            // A disconnected endpoint can already have released its COM wrapper.
        }
        finally
        {
            _endpoint = null;
        }
    }

    [ComImport, Guid("BCDE0395-E52F-467C-8E3D-C4579291692E")]
    private class MMDeviceEnumeratorComObject
    {
    }

    [ComImport, Guid("A95664D2-9614-4F35-A746-DE8DB63617E6"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IMMDeviceEnumerator
    {
        [PreserveSig]
        int EnumAudioEndpoints(int dataFlow, int stateMask, out IntPtr devices);

        [PreserveSig]
        int GetDefaultAudioEndpoint(int dataFlow, int role, out IMMDevice endpoint);
    }

    [ComImport, Guid("D666063F-1587-4E43-81F1-B948E807363F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IMMDevice
    {
        [PreserveSig]
        int Activate(ref Guid iid, int clsCtx, IntPtr activationParams, [MarshalAs(UnmanagedType.IUnknown)] out object iface);
    }

    [ComImport, Guid("5CDF2C82-841E-4546-9722-0CF74078229A"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IAudioEndpointVolume
    {
        [PreserveSig]
        int RegisterControlChangeNotify(IntPtr notify);

        [PreserveSig]
        int UnregisterControlChangeNotify(IntPtr notify);

        [PreserveSig]
        int GetChannelCount(out uint count);

        [PreserveSig]
        int SetMasterVolumeLevel(float levelDb, ref Guid eventContext);

        [PreserveSig]
        int SetMasterVolumeLevelScalar(float level, ref Guid eventContext);

        [PreserveSig]
        int GetMasterVolumeLevel(out float levelDb);

        [PreserveSig]
        int GetMasterVolumeLevelScalar(out float level);
    }
}

// Coalesces rapid scroll wheel deltas off the UI thread so volume scrolling never stalls WinForms.
internal sealed class VolumeStepQueue(Action<float> applyDelta, Action<Exception> onError)
{
    private readonly object _gate = new();
    private float _pendingDelta;
    private Task? _worker;

    internal Task Enqueue(float delta)
    {
        lock (_gate)
        {
            _pendingDelta = Math.Clamp(_pendingDelta + delta, -1f, 1f);
            return _worker ??= Task.Run(Drain);
        }
    }

    private void Drain()
    {
        while (true)
        {
            float delta;
            lock (_gate)
            {
                if (Math.Abs(_pendingDelta) < 0.0001f)
                {
                    _pendingDelta = 0f;
                    _worker = null;
                    return;
                }
                delta = _pendingDelta;
                _pendingDelta = 0f;
            }

            try
            {
                applyDelta(delta);
            }
            catch (Exception exception)
            {
                onError(exception);
            }
        }
    }

    internal static bool SelfTest()
    {
        using var firstStarted = new ManualResetEventSlim();
        using var releaseFirst = new ManualResetEventSlim();
        var deltas = new List<float>();
        var errors = 0;
        var queue = new VolumeStepQueue(
            delta =>
            {
                lock (deltas) deltas.Add(delta);
                if (deltas.Count != 1) return;
                firstStarted.Set();
                if (!releaseFirst.Wait(5000)) throw new TimeoutException();
                throw new InvalidOperationException("Simulated COM failure.");
            },
            _ => Interlocked.Increment(ref errors));

        var first = queue.Enqueue(0.02f);
        try
        {
            if (!firstStarted.Wait(2000)) return false;
            var second = queue.Enqueue(0.04f);
            var third = queue.Enqueue(-0.01f);
            if (!ReferenceEquals(first, second) || !ReferenceEquals(first, third)) return false;
            releaseFirst.Set();
            if (!third.Wait(2000)) return false;
            lock (deltas)
            {
                if (deltas.Count != 2 ||
                    Math.Abs(deltas[0] - 0.02f) > 0.0001f ||
                    Math.Abs(deltas[1] - 0.03f) > 0.0001f ||
                    errors != 1)
                {
                    return false;
                }
            }

            if (!queue.Enqueue(2.5f).Wait(2000)) return false;
            lock (deltas) return deltas.Count == 3 && Math.Abs(deltas[2] - 1f) < 0.0001f;
        }
        finally
        {
            releaseFirst.Set();
            first.Wait(6000);
        }
    }
}
