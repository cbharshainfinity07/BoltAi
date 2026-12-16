using System.Runtime.InteropServices;
using Serilog;

namespace Bolt.Shell.Sense;

/// <summary>
/// Reads and sets the default output device's master volume for the media player's slider. Every change Bolt makes
/// carries <see cref="Context"/>, so the volume sense can tell it apart from the user's own volume keys and not
/// pop a volume card for it. Core Audio is called on a pool (MTA) thread; while a drag sends many values, only the
/// newest pending one is applied.
/// </summary>
internal static class VolumeControl
{
    /// <summary>Event context tag on volume changes made by Bolt.</summary>
    public static readonly Guid Context = new("6d1a5c7e-3b4f-4e8a-9c21-7f0e2b9a4d13");

    static readonly object Gate = new();
    static float? _pendingLevel;
    static bool? _pendingMute;
    static bool _running;

    /// <summary>Current level (0–1) and mute of the default output, or null if there is none.</summary>
    public static Task<(float Level, bool Muted)?> GetAsync() => Task.Run<(float, bool)?>(() =>
    {
        try
        {
            return With(v => v.GetMasterVolumeLevelScalar(out float l) == 0 && v.GetMute(out bool m) == 0 ? (l, m) : ((float, bool)?)null);
        }
        catch (Exception ex) { Log.Warning(ex, "Volume read failed"); return null; }
    });

    /// <summary>Sets the level (and unmutes when raising it from muted). Fire and forget.</summary>
    public static void Set(float level, bool? mute = null)
    {
        lock (Gate)
        {
            _pendingLevel = Math.Clamp(level, 0f, 1f);
            if (mute is not null) _pendingMute = mute;
            if (_running) return;
            _running = true;
        }
        ThreadPool.QueueUserWorkItem(_ => Drain());
    }

    public static void SetMute(bool mute)
    {
        lock (Gate)
        {
            _pendingMute = mute;
            if (_running) return;
            _running = true;
        }
        ThreadPool.QueueUserWorkItem(_ => Drain());
    }

    static void Drain()
    {
        while (true)
        {
            float? level; bool? mute;
            lock (Gate)
            {
                level = _pendingLevel; mute = _pendingMute;
                _pendingLevel = null; _pendingMute = null;
                if (level is null && mute is null) { _running = false; return; }
            }
            try
            {
                With<object?>(v =>
                {
                    var ctx = Context;
                    if (level is { } l) v.SetMasterVolumeLevelScalar(l, ref ctx);
                    if (mute is { } m) v.SetMute(m, ref ctx);
                    return null;
                });
            }
            catch (Exception ex) { Log.Warning(ex, "Volume set failed"); }
        }
    }

    static T? With<T>(Func<IAudioEndpointVolume, T?> f)
    {
        var en = (IMMDeviceEnumerator)new MMDeviceEnumeratorComObject();
        try
        {
            if (en.GetDefaultAudioEndpoint(CoreAudio.eRender, CoreAudio.eMultimedia, out var dev) != 0 || dev is null) return default;
            try
            {
                var iid = CoreAudio.IID_IAudioEndpointVolume;
                if (dev.Activate(ref iid, CoreAudio.CLSCTX_ALL, IntPtr.Zero, out var o) != 0) return default;
                var vol = (IAudioEndpointVolume)o;
                try { return f(vol); }
                finally { Marshal.ReleaseComObject(vol); }
            }
            finally { Marshal.ReleaseComObject(dev); }
        }
        finally { Marshal.ReleaseComObject(en); }
    }
}
