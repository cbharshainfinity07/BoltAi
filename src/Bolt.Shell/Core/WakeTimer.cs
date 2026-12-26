using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;
using Serilog;

namespace Bolt.Shell.Core;

/// <summary>
/// Asks Windows to wake a sleeping PC shortly before an alarm. Windows does so when "Allow wake timers" is on in its power settings, as it is
/// from the start when plugged in; on battery it usually isn't. A PC that is shut down can't be woken by any program.
/// </summary>
public static class WakeTimer
{
    /// <summary>Awake this long before the alarm: the sound card and the network need a moment.</summary>
    static readonly TimeSpan Early = TimeSpan.FromSeconds(20);

    [DllImport("kernel32", CharSet = CharSet.Unicode, SetLastError = true)] static extern IntPtr CreateWaitableTimerW(IntPtr security, bool manualReset, string? name);
    [DllImport("kernel32", SetLastError = true)] static extern bool SetWaitableTimer(SafeWaitHandle timer, in long due, int period, IntPtr routine, IntPtr arg, bool resume);
    [DllImport("kernel32")] static extern bool CancelWaitableTimer(SafeWaitHandle timer);
    [DllImport("kernel32")] static extern uint SetThreadExecutionState(uint state);
    const uint Continuous = 0x80000000, SystemNeeded = 1, DisplayNeeded = 2;
    const int NotSupported = 50;

    sealed class Handle : WaitHandle { public Handle(IntPtr h) => SafeWaitHandle = new SafeWaitHandle(h, true); }

    static readonly object Gate = new();
    static Handle? _timer;
    static RegisteredWaitHandle? _wait;
    static DateTime? _set;

    /// <summary>Raised on a pool thread when the time has come, whether the PC slept or not.</summary>
    public static event Action? Due;

    /// <summary>The next alarm, or null for none. Only the nearest counts; call it again after every change.</summary>
    public static bool Set(DateTime? alarm)
    {
        lock (Gate)
        {
            var at = alarm - Early;
            if (at <= DateTime.Now) at = null;          // about to ring: awake anyway
            if (at == _set) return at is not null;
            _set = at;
            try
            {
                if (at is not { } when) { if (_timer is not null) CancelWaitableTimer(_timer.SafeWaitHandle); return false; }
                if (_timer is null)
                {
                    var h = CreateWaitableTimerW(IntPtr.Zero, false, null);
                    if (h == IntPtr.Zero) { Log.Warning("Wake timer: Windows gave none ({Err})", Marshal.GetLastWin32Error()); return false; }
                    _timer = new Handle(h);
                    _wait = ThreadPool.RegisterWaitForSingleObject(_timer, (_, _) => Fired(), null, Timeout.Infinite, false);
                }
                Marshal.SetLastSystemError(0);
                bool ok = SetWaitableTimer(_timer.SafeWaitHandle, when.ToUniversalTime().ToFileTimeUtc(), 0, IntPtr.Zero, IntPtr.Zero, true);
                bool wakes = ok && Marshal.GetLastSystemError() != NotSupported;
                Log.Information("Wake timer: set for {At:HH:mm:ss}{Can}", when, wakes ? "" : ", but this PC can't wake by itself");
                return wakes;
            }
            catch (Exception ex) { Log.Warning("Wake timer: {Err}", ex.Message); return false; }
        }
    }

    static void Fired()
    {
        lock (Gate) _set = null;
        SetThreadExecutionState(SystemNeeded);          // otherwise a PC that woke by itself soon goes back to sleep
        Log.Information("Wake timer: an alarm is about to ring");
        Due?.Invoke();
    }

    /// <summary>While something rings, the PC and its screen stay on. Call both from the same thread.</summary>
    public static void StayAwake(bool on) => SetThreadExecutionState(on ? Continuous | SystemNeeded | DisplayNeeded : Continuous);
}
