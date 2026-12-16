using System.Diagnostics;
using System.Runtime.InteropServices;
using Microsoft.Win32;
using Bolt.Shell.Core;
using Serilog;

namespace Bolt.Shell.Sense;

/// <summary>A real system event, ready for the island. Timestamp = Stopwatch ticks when Windows told us.</summary>
public sealed record SenseEvent(string Source, IslandContent Content, TimeSpan Duration, long Timestamp, string Label);

/// <summary>Listens to one family of Windows events. Must not poll.</summary>
public interface ISenseSource : IDisposable
{
    string Name { get; }
    void Start(Action<SenseEvent> raise);
}

internal static class SenseClock
{
    public static long Now => Stopwatch.GetTimestamp();
}

/// <summary>Event-driven registry watch (RegNotifyChangeKeyValue), re-armed after each change. No polling.</summary>
internal sealed class RegistryWatcher : IDisposable
{
    const int REG_NOTIFY_CHANGE_NAME = 0x1, REG_NOTIFY_CHANGE_LAST_SET = 0x4, REG_NOTIFY_THREAD_AGNOSTIC = 0x10000000;

    readonly RegistryKey _key;
    readonly AutoResetEvent _signal = new(false);
    readonly RegisteredWaitHandle _wait;
    readonly Action _changed;
    volatile bool _disposed;

    public RegistryWatcher(RegistryKey root, string path, Action changed)
    {
        _key = root.OpenSubKey(path, writable: false) ?? throw new InvalidOperationException($"Registry key not found: {path}");
        _changed = changed;
        Arm();
        _wait = ThreadPool.RegisterWaitForSingleObject(_signal, (_, _) =>
        {
            if (_disposed) return;
            Arm();
            try { _changed(); } catch (Exception ex) { Log.Warning(ex, "Registry change handler failed"); }
        }, null, Timeout.Infinite, executeOnlyOnce: false);
    }

    void Arm() => RegNotifyChangeKeyValue(_key.Handle.DangerousGetHandle(), true,
        REG_NOTIFY_CHANGE_NAME | REG_NOTIFY_CHANGE_LAST_SET | REG_NOTIFY_THREAD_AGNOSTIC, _signal.SafeWaitHandle.DangerousGetHandle(), true);

    public object? Read(string name) => _key.GetValue(name);

    public void Dispose()
    {
        _disposed = true;
        _wait.Unregister(null);
        _key.Dispose();
        _signal.Dispose();
    }

    [DllImport("advapi32")]
    static extern int RegNotifyChangeKeyValue(IntPtr hKey, bool watchSubtree, int filter, IntPtr hEvent, bool asynchronous);
}

/// <summary>Coalesces bursts of events (e.g. network changes) into one call after a short quiet period.</summary>
internal sealed class Debouncer(TimeSpan quiet, Action action) : IDisposable
{
    readonly Timer _timer = new(_ => { try { action(); } catch (Exception ex) { Log.Warning(ex, "Debounced handler failed"); } });
    public void Kick() => _timer.Change(quiet, Timeout.InfiniteTimeSpan);
    public void Dispose() => _timer.Dispose();
}

/// <summary>
/// Subscribes to Windows Notification Facility state changes (ntdll). WNF isn't a documented public API; it is the
/// shell's own publish/subscribe channel and is only read here, never written. Used where Windows raises no
/// public event (Night light on build 26300 writes its registry blob without registry change notifications).
/// If a subscription fails the source simply stays quiet.
/// </summary>
internal sealed class WnfWatcher : IDisposable
{
    delegate int WnfCallback(ulong stateName, uint changeStamp, IntPtr typeId, IntPtr context, IntPtr buffer, uint length);

    [DllImport("ntdll.dll")]
    static extern int RtlSubscribeWnfStateChangeNotification(out IntPtr subscription, ulong stateName, uint changeStamp,
        WnfCallback callback, IntPtr context, IntPtr typeId, uint serializationGroup, uint unknown);
    [DllImport("ntdll.dll")] static extern int RtlUnsubscribeWnfStateChangeNotification(IntPtr subscription);
    [DllImport("ntdll.dll")]
    static extern int NtQueryWnfStateData(ref ulong stateName, IntPtr typeId, IntPtr scope, out uint changeStamp, byte[]? buffer, ref uint size);

    readonly WnfCallback _cb;   // kept alive for the native side
    readonly List<IntPtr> _subs = new();

    public int Count => _subs.Count;

    public WnfWatcher(IEnumerable<ulong> names, Action changed)
    {
        _cb = (_, _, _, _, _, _) => { try { changed(); } catch (Exception ex) { Log.Warning(ex, "WNF handler failed"); } return 0; };
        foreach (var n in names)
        {
            // start from the current stamp so only new changes call back
            ulong name = n; uint size = 0;
            NtQueryWnfStateData(ref name, IntPtr.Zero, IntPtr.Zero, out uint stamp, null, ref size);
            if (RtlSubscribeWnfStateChangeNotification(out var sub, n, stamp, _cb, IntPtr.Zero, IntPtr.Zero, 0, 0) == 0)
                _subs.Add(sub);
        }
    }

    public void Dispose()
    {
        foreach (var s in _subs) RtlUnsubscribeWnfStateChangeNotification(s);
        _subs.Clear();
    }
}
