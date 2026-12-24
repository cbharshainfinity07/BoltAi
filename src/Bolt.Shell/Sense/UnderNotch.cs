using System.Runtime.InteropServices;
using System.Windows.Threading;
using Serilog;

namespace Bolt.Shell.Sense;

/// <summary>
/// Is an app window under the notch (Chrome's tabs, say)? Then the resting notch gets out of the way. Told by Windows when
/// windows come forward, move, or are minimised; nothing polls. Moves are only followed for the window in front.
/// </summary>
public sealed class UnderNotch : IDisposable
{
    readonly Func<(int L, int T, int R, int B)> _spot;
    readonly WinEventProc _proc;                    // kept alive while the hooks exist
    readonly DispatcherTimer _soon, _later;
    readonly List<IntPtr> _hooks = [];
    IntPtr _moves, _front;
    uint _thread;
    long _freeSince;            // switching windows leaves the spot free for a blink: no reason to come out

    public bool Covered { get; private set; }
    public event Action? Changed;

    /// <param name="spot">The notch's resting place, in screen pixels.</param>
    public UnderNotch(Func<(int L, int T, int R, int B)> spot)
    {
        _spot = spot;
        _proc = OnEvent;
        _soon = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(120) };
        _soon.Tick += (_, _) => { _soon.Stop(); Check(); };
        _later = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(700) };   // a closing window can linger a moment
        _later.Tick += (_, _) => { _later.Stop(); Check(); };
        foreach (var (a, b) in new[] { (FOREGROUND, FOREGROUND), (MOVESIZEEND, MOVESIZEEND), (MINIMIZESTART, MINIMIZEEND) })
            _hooks.Add(SetWinEventHook(a, b, IntPtr.Zero, _proc, 0, 0, 0));
        Follow();
        Ask();
    }

    void OnEvent(IntPtr hook, uint ev, IntPtr hwnd, int idObject, int idChild, uint thread, uint time)
    {
        if (ev == LOCATIONCHANGE && (idObject != 0 || idChild != 0 || hwnd != _front)) return;   // carets, controls
        if (ev == FOREGROUND) Follow();
        Ask();
    }

    public void Ask()
    {
        if (!_soon.IsEnabled) _soon.Start();
        _later.Stop(); _later.Start();
    }

    /// <summary>Listens for moves (maximise, snap) of the front window's own thread only.</summary>
    void Follow()
    {
        _front = GetForegroundWindow();
        uint t = _front == IntPtr.Zero ? 0 : GetWindowThreadProcessId(_front, out _);
        if (t == _thread) return;
        _thread = t;
        if (_moves != IntPtr.Zero) UnhookWinEvent(_moves);
        _moves = t == 0 ? IntPtr.Zero : SetWinEventHook(LOCATIONCHANGE, LOCATIONCHANGE, IntPtr.Zero, _proc, 0, t, 0);
    }

    void Check()
    {
        var s = _spot();
        IntPtr found = IntPtr.Zero;
        EnumWindows((h, _) =>
        {
            if (IsIconic(h) || !WindowFront.IsAppWindow(h) || !GetWindowRect(h, out var r)) return true;
            if (r.Left >= s.R || r.Right <= s.L || r.Top >= s.B || r.Bottom <= s.T) return true;
            if (DwmGetWindowAttribute(h, 14 /* DWMWA_CLOAKED */, out int cloaked, 4) == 0 && cloaked != 0) return true;   // another desktop, a sleeping Store app
            found = h;
            return false;
        }, IntPtr.Zero);
        bool covered = found != IntPtr.Zero;
        if (covered) _freeSince = 0;
        else if (Covered)
        {
            if (_freeSince == 0) _freeSince = Environment.TickCount64;
            if (Environment.TickCount64 - _freeSince < 500) { _later.Stop(); _later.Start(); return; }
        }
        if (covered == Covered) return;
        Covered = covered;
        Log.Information("Notch: {What}", covered ? "a window is under it" : "nothing is under it");
        Changed?.Invoke();
    }

    public void Dispose()
    {
        _soon.Stop(); _later.Stop();
        foreach (var h in _hooks) if (h != IntPtr.Zero) UnhookWinEvent(h);
        if (_moves != IntPtr.Zero) UnhookWinEvent(_moves);
        _hooks.Clear(); _moves = IntPtr.Zero;
    }

    const uint FOREGROUND = 0x3, MOVESIZEEND = 0xB, MINIMIZESTART = 0x16, MINIMIZEEND = 0x17, LOCATIONCHANGE = 0x800B;

    [StructLayout(LayoutKind.Sequential)] struct RECT { public int Left, Top, Right, Bottom; }
    delegate void WinEventProc(IntPtr hook, uint ev, IntPtr hwnd, int idObject, int idChild, uint thread, uint time);
    delegate bool EnumProc(IntPtr h, IntPtr l);
    [DllImport("user32")] static extern IntPtr SetWinEventHook(uint min, uint max, IntPtr mod, WinEventProc proc, uint pid, uint tid, uint flags);
    [DllImport("user32")] static extern bool UnhookWinEvent(IntPtr h);
    [DllImport("user32")] static extern bool EnumWindows(EnumProc p, IntPtr l);
    [DllImport("user32")] static extern IntPtr GetForegroundWindow();
    [DllImport("user32")] static extern uint GetWindowThreadProcessId(IntPtr h, out uint pid);
    [DllImport("user32")] static extern bool IsIconic(IntPtr h);
    [DllImport("user32")] static extern bool GetWindowRect(IntPtr h, out RECT r);
    [DllImport("dwmapi")] static extern int DwmGetWindowAttribute(IntPtr h, int a, out int v, int size);
}
