using System.Runtime.InteropServices;
using System.Text;
using System.Windows.Threading;
using System.Threading;
using Serilog;

namespace Bolt.Shell.Sense;

/// <summary>
/// Brings the window of an app Bolt just launched to the front. Windows' foreground lock only lets the app the
/// user last typed into take focus, so an app started from a voice command opens behind the current window.
/// For a few seconds after a launch this listens for a new top-level window to be shown (a WinEvent, not
/// polling) and activates it. Only windows that appear in that short span are touched, and only once.
/// </summary>
public static class WindowFront
{
    static IntPtr _hook, _uncover;       // Windows keeps a Store app's window (Calculator) hidden under a "cloak" and only takes that off
    static WinEventProc? _proc;          // kept alive while the hook exists
    static DispatcherTimer? _timer;
    static string _name = "";
    static TaskCompletionSource<bool>? _shown;

    /// <summary>
    /// Call on the UI thread right before starting the app. The task ends true when a new window was brought to
    /// the front, false when none appeared in time (or Windows refused), so a chain of commands can wait for it.
    /// </summary>
    public static Task<bool> ExpectWindow(string appName, Dispatcher ui, double seconds = 8)
    {
        Stop();
        _name = appName;
        var tcs = _shown = new TaskCompletionSource<bool>();
        _proc = OnEvent;
        _hook = SetWinEventHook(EVENT_OBJECT_SHOW, EVENT_OBJECT_SHOW, IntPtr.Zero, _proc, 0, 0,
                                WINEVENT_OUTOFCONTEXT | WINEVENT_SKIPOWNPROCESS);
        _uncover = SetWinEventHook(EVENT_OBJECT_UNCLOAKED, EVENT_OBJECT_UNCLOAKED, IntPtr.Zero, _proc, 0, 0,
                                   WINEVENT_OUTOFCONTEXT | WINEVENT_SKIPOWNPROCESS);
        if (_hook == IntPtr.Zero) { Log.Debug("WindowFront: no hook"); Stop(); return tcs.Task; }
        _timer = new DispatcherTimer(TimeSpan.FromSeconds(seconds), DispatcherPriority.Background, (_, _) =>
        {
            Log.Information("WindowFront: no new window from {App} within {S} s", _name, seconds);
            Stop();
        }, ui);
        _timer.Start();
        return tcs.Task;
    }

    static void Stop(bool shown = false)
    {
        _shown?.TrySetResult(shown); _shown = null;
        _timer?.Stop(); _timer = null;
        if (_hook != IntPtr.Zero) { UnhookWinEvent(_hook); _hook = IntPtr.Zero; }
        if (_uncover != IntPtr.Zero) { UnhookWinEvent(_uncover); _uncover = IntPtr.Zero; }
    }

    static void OnEvent(IntPtr hook, uint ev, IntPtr hwnd, int idObject, int idChild, uint thread, uint time)
    {
        if (idObject != OBJID_WINDOW || idChild != 0 || hwnd == IntPtr.Zero) return;
        if (!IsAppWindow(hwnd)) return;
        bool ok = Activate(hwnd);
        Log.Information("WindowFront: brought {Title} to the front ({Ok})", Title(hwnd), ok ? "ok" : "Windows refused");
        Stop(ok);
    }

    /// <summary>
    /// A normal, visible, top-level app window: not a tool window, popup menu, tooltip or owned dialog, and of real
    /// size. No title or standard caption is required: Chrome draws its own title bar and sets its title only after
    /// the window is shown (the first version required both and missed Chrome, 2026-12-07).
    /// </summary>
    internal static bool IsAppWindow(IntPtr h)
    {
        if (GetAncestor(h, GA_ROOT) != h || !IsWindowVisible(h) || GetWindow(h, GW_OWNER) != IntPtr.Zero) return false;
        long style = GetWindowLongPtr(h, GWL_STYLE).ToInt64(), ex = GetWindowLongPtr(h, GWL_EXSTYLE).ToInt64();
        if ((ex & WS_EX_TOOLWINDOW) != 0 || (ex & WS_EX_NOACTIVATE) != 0) return false;
        if ((style & WS_MINIMIZEBOX) == 0 && (ex & WS_EX_APPWINDOW) == 0) return false;   // popups, splash screens
        return GetWindowRect(h, out var r) && r.Right - r.Left >= 200 && r.Bottom - r.Top >= 150;
    }

    /// <summary>The window, or a dialog it owns (Acrobat's "Welcome" box takes the focus when Acrobat is switched to), is in front.</summary>
    static bool IsFront(IntPtr h)
    {
        IntPtr fg = GetForegroundWindow();
        return fg == h || (fg != IntPtr.Zero && GetAncestor(fg, 3 /* GA_ROOTOWNER */) == h);
    }

    /// <summary>Restores and activates a window; true only if it really is the foreground window afterwards.</summary>
    internal static bool Activate(IntPtr h)
    {
        if (IsIconic(h)) ShowWindow(h, SW_RESTORE);
        // Windows only lets the app that got the last input change the front window. After "Hey Bolt" no input
        // reached Bolt, so send an empty mouse input (no movement, no click): PowerToys' workaround. No keys are sent.
        if (!IsFront(h)) Bolt.Shell.Tools.Keyboard.EmptyMouseInput();
        IntPtr fg = GetForegroundWindow();
        uint fgThread = fg == IntPtr.Zero ? 0 : GetWindowThreadProcessId(fg, out _);
        uint me = GetCurrentThreadId();
        bool attached = fgThread != 0 && fgThread != me && AttachThreadInput(me, fgThread, true);
        try
        {
            BringWindowToTop(h);
            SetForegroundWindow(h);
            if (IsFront(h)) return true;
        }
        finally { if (attached) AttachThreadInput(me, fgThread, false); }
        // Windows' foreground lock can refuse when Bolt isn't the front app (switching to Acrobat, 2026-12-08).
        // SwitchToThisWindow is what Alt+Tab uses and isn't bound by it; it acts a moment later, so check briefly.
        SwitchToThisWindow(h, true);
        for (int i = 0; i < 8 && !IsFront(h); i++) Thread.Sleep(40);
        return IsFront(h);
    }

    internal static string Title(IntPtr h)
    {
        var sb = new StringBuilder(256);
        GetWindowText(h, sb, sb.Capacity);
        return sb.ToString();
    }

    delegate void WinEventProc(IntPtr hook, uint ev, IntPtr hwnd, int idObject, int idChild, uint thread, uint time);

    const uint EVENT_OBJECT_SHOW = 0x8002, EVENT_OBJECT_UNCLOAKED = 0x8018, WINEVENT_OUTOFCONTEXT = 0x0000, WINEVENT_SKIPOWNPROCESS = 0x0002;
    const int OBJID_WINDOW = 0, GA_ROOT = 2, GW_OWNER = 4, GWL_STYLE = -16, GWL_EXSTYLE = -20, SW_RESTORE = 9;
    const long WS_MINIMIZEBOX = 0x00020000, WS_EX_TOOLWINDOW = 0x00000080, WS_EX_APPWINDOW = 0x00040000, WS_EX_NOACTIVATE = 0x08000000;

    [StructLayout(LayoutKind.Sequential)] struct RECT { public int Left, Top, Right, Bottom; }
    [DllImport("user32")] static extern bool GetWindowRect(IntPtr h, out RECT r);

    [DllImport("user32")] static extern IntPtr SetWinEventHook(uint min, uint max, IntPtr mod, WinEventProc proc, uint pid, uint tid, uint flags);
    [DllImport("user32")] static extern bool UnhookWinEvent(IntPtr hook);
    [DllImport("user32")] static extern IntPtr GetAncestor(IntPtr h, int flags);
    [DllImport("user32")] static extern IntPtr GetWindow(IntPtr h, int cmd);
    [DllImport("user32")] static extern bool IsWindowVisible(IntPtr h);
    [DllImport("user32")] static extern bool IsIconic(IntPtr h);
    [DllImport("user32")] static extern bool ShowWindow(IntPtr h, int cmd);
    [DllImport("user32")] static extern IntPtr GetWindowLongPtr(IntPtr h, int index);
    [DllImport("user32")] static extern int GetWindowTextLength(IntPtr h);
    [DllImport("user32", CharSet = CharSet.Unicode)] static extern int GetWindowText(IntPtr h, StringBuilder s, int max);
    [DllImport("user32")] static extern IntPtr GetForegroundWindow();
    [DllImport("user32")] static extern uint GetWindowThreadProcessId(IntPtr h, out uint pid);
    [DllImport("kernel32")] static extern uint GetCurrentThreadId();
    [DllImport("user32")] static extern bool AttachThreadInput(uint a, uint b, bool attach);
    [DllImport("user32")] static extern bool BringWindowToTop(IntPtr h);
    [DllImport("user32")] static extern void SwitchToThisWindow(IntPtr h, bool altTab);
    [DllImport("user32")] static extern bool SetForegroundWindow(IntPtr h);
}
