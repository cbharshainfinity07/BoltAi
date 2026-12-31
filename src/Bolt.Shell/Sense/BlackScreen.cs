using System.Runtime.InteropServices;
using Serilog;

namespace Bolt.Shell.Sense;

/// <summary>
/// This PC's own screen goes black while its owner uses it from the phone. A black window lies over everything; Windows leaves it out of every
/// picture of the screen, and mouse and keys sent by the phone go through it. Windows also blackens what it shows last of all (as its Magnifier
/// changes colours), because the Start menu and notifications come above any window. A key or a click on the PC itself never reaches what is
/// under it: the PC locks. It stays black after the phone is gone, until the phone switches it off or somebody signs in here.
/// </summary>
public static class BlackScreen
{
    static readonly object Gate = new();
    static Cover? _cover;

    public static bool On => _cover is not null;
    /// <summary>It went black, or it's over. Comes from any thread.</summary>
    public static event Action? Changed;

    // tests put their own in place: a test PC can't be locked and has no real fingers
    internal static Func<bool> LockNow = () => LockWorkStation();
    internal static Func<bool> IsLocked = () => LockedPc.Now;
    internal static bool Pictured, SentCounts, Plain;      // the cover shows in pictures too; sent keys and clicks count as somebody's hand; the window alone

    /// <summary>null when done, else why not: "locked", "nolock" (locking is switched off on this PC) or "cant".</summary>
    public static string? Turn(bool on)
    {
        lock (Gate)
        {
            if (on == On) return null;
            if (!on) { _cover?.End(); return null; }
            if (IsLocked()) return "locked";
            if (Microsoft.Win32.Registry.GetValue(@"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Policies\System", "DisableLockWorkstation", 0) is 1) return "nolock";
            var c = new Cover();
            if (!c.Start()) return "cant";
            Changed?.Invoke();
            return null;
        }
    }

    /// <summary>Bolt closes: what was hidden isn't shown to whoever stands there.</summary>
    public static void Leave()
    {
        if (!On || !LockNow()) return;
        for (int i = 0; i < 30 && !IsLocked(); i++) Thread.Sleep(100);
    }

    sealed class Cover
    {
        readonly ManualResetEventSlim _ready = new(), _gone = new();
        WndProc? _proc; HookProc? _keys, _mouse;
        IntPtr _h, _keyHook, _mouseHook;
        bool _ok, _magnifier, _dyed;
        float[] _colours = new float[25];
        long _asked, _hooked;

        public bool Start()
        {
            new Thread(Run) { IsBackground = true, Name = "Black screen", Priority = ThreadPriority.AboveNormal }.Start();
            _ready.Wait();
            return _ok;
        }

        public void End() { PostMessage(_h, WM_CLOSE, 0, 0); _gone.Wait(3000); }

        void Run()
        {
            try
            {
                _ok = Make();
                if (_ok) { _cover = this; Log.Information("Black screen: on (colours {Dyed})", _dyed ? "too" : "not possible here"); }
                _ready.Set();
                if (_ok) while (GetMessage(out var m, IntPtr.Zero, 0, 0) > 0) DispatchMessage(ref m);
            }
            catch (Exception ex) { Log.Error(ex, "Black screen: stopped"); _ok = false; if (_cover == this) LockNow(); }
            finally
            {
                Unhook();
                if (_dyed) MagSetFullscreenColorEffect(_colours);
                if (_magnifier) { MagShowSystemCursor(true); MagUninitialize(); }
                if (_h != IntPtr.Zero) DestroyWindow(_h);
                bool was = _cover == this;
                if (was) _cover = null;
                _ready.Set(); _gone.Set();
                if (was) { Log.Information("Black screen: off"); Changed?.Invoke(); }
            }
        }

        bool Make()
        {
            _proc = Proc; _keys = Key; _mouse = Mouse;
            var c = new WNDCLASS { proc = Marshal.GetFunctionPointerForDelegate(_proc), instance = GetModuleHandle(null), background = GetStockObject(4 /* BLACK_BRUSH */), name = "BoltBlack" + Environment.TickCount64 };
            if (RegisterClass(ref c) == 0) return Failed("window class");
            // through it go the phone's clicks: layered and transparent; never in front, never in the taskbar, on every desktop
            _h = CreateWindowEx(0x80000 | 0x20 | 0x8 | 0x80 | 0x08000000, c.name, "Bolt: screen off", 0x80000000, 0, 0, 1, 1, IntPtr.Zero, IntPtr.Zero, c.instance, IntPtr.Zero);
            if (_h == IntPtr.Zero) return Failed("window");
            SetLayeredWindowAttributes(_h, 0, 255, 2);
            if (!Pictured && (!SetWindowDisplayAffinity(_h, 0x11) || !GetWindowDisplayAffinity(_h, out uint how) || how != 0x11)) return Failed("hiding it from pictures (Windows 10 2004 or newer is needed)");
            if (!Hook()) return Failed("watching the keyboard and the mouse");
            var touch = new[] { new RAWINPUTDEVICE { page = 0x0D, usage = 0x04, flags = 0x100, window = _h }, new RAWINPUTDEVICE { page = 0x0D, usage = 0x02, flags = 0x100, window = _h } };      // fingers and pens on the screen itself
            RegisterRawInputDevices(touch, 2, Marshal.SizeOf<RAWINPUTDEVICE>());

            int before = Brightest();
            Place();
            _magnifier = MagInitialize();
            if (_magnifier)
            {
                MagShowSystemCursor(false);
                var black = new float[25]; black[18] = black[24] = 1;      // every colour becomes none
                _dyed = !Plain && MagGetFullscreenColorEffect(_colours) && MagSetFullscreenColorEffect(black);
            }
            if (Pictured) { SetTimer(_h, 1, 200, IntPtr.Zero); return true; }
            Settle();
            if (_dyed && before > 40 && Brightest() < 12)      // here Windows blackens its pictures as well: the window alone, then
            {
                MagSetFullscreenColorEffect(_colours); _dyed = false; Settle();
            }
            if (before > 40 && Brightest() < 12) return Failed("a picture of the screen under it");
            SetTimer(_h, 1, 200, IntPtr.Zero);
            return true;
        }

        static bool Failed(string what) { Log.Warning("Black screen: not possible here: {What} ({Error})", what, Marshal.GetLastWin32Error()); return false; }
        static void Settle() { for (int i = 0; i < 4; i++) if (DwmFlush() != 0) Thread.Sleep(17); }

        void Place() => SetWindowPos(_h, -1, GetSystemMetrics(76), GetSystemMetrics(77), GetSystemMetrics(78), GetSystemMetrics(79), 0x10 | 0x40);      // all screens together

        bool Hook()
        {
            Unhook();
            _keyHook = SetWindowsHookEx(13, _keys!, GetModuleHandle(null), 0);
            _mouseHook = SetWindowsHookEx(14, _mouse!, GetModuleHandle(null), 0);
            _hooked = Environment.TickCount64;
            return _keyHook != IntPtr.Zero && _mouseHook != IntPtr.Zero;
        }
        void Unhook()
        {
            if (_keyHook != IntPtr.Zero) UnhookWindowsHookEx(_keyHook);
            if (_mouseHook != IntPtr.Zero) UnhookWindowsHookEx(_mouseHook);
            _keyHook = _mouseHook = IntPtr.Zero;
        }

        IntPtr Key(int code, IntPtr w, IntPtr l)
        {
            if (code < 0 || (Marshal.ReadInt32(l, 8) & 0x10) != 0 && !SentCounts) return CallNextHookEx(IntPtr.Zero, code, w, l);      // the phone's keys
            if (w is 0x100 or 0x104 && Marshal.ReadInt32(l) != 0xFF) Touched("a key");
            else if (w is 0x101 or 0x105) return CallNextHookEx(IntPtr.Zero, code, w, l);      // a key that was already down is let go
            return 1;
        }

        IntPtr Mouse(int code, IntPtr w, IntPtr l)
        {
            if (code < 0 || (Marshal.ReadInt32(l, 12) & 1) != 0 && !SentCounts) return CallNextHookEx(IntPtr.Zero, code, w, l);
            if (w is 0x201 or 0x204 or 0x207 or 0x20B) Touched("a click");
            else if (w is 0x202 or 0x205 or 0x208 or 0x20C) return CallNextHookEx(IntPtr.Zero, code, w, l);
            return 1;      // a bump against the table moves nothing
        }

        void Touched(string what)
        {
            long now = Environment.TickCount64;
            if (_asked != 0 && now - _asked < 2000) return;
            _asked = now;
            Log.Information("Black screen: {What} on this PC, so it locks", what);
            PostMessage(_h, WM_APP, 0, 0);      // not from inside the hook: Windows waits for that
        }

        IntPtr Proc(IntPtr h, uint m, IntPtr w, IntPtr l)
        {
            switch (m)
            {
                case WM_APP: if (!LockNow()) Log.Warning("Black screen: Windows didn't lock ({Error}); it stays black", Marshal.GetLastWin32Error()); return 0;
                case 0xFF: Touched("a touch"); break;
                case WM_CLOSE: PostQuitMessage(0); return 0;
                case 0x113:
                    if (IsLocked()) { PostQuitMessage(0); return 0; }      // the lock screen is in the way now, and has to be seen
                    Place();
                    if (Environment.TickCount64 - _hooked > 20000) Hook();      // Windows drops a hook that was once too slow, without a word
                    return 0;
            }
            return DefWindowProc(h, m, w, l);
        }
    }

    /// <summary>The brightest point in a small picture of the screen, 0 to 255.</summary>
    internal static int Brightest()
    {
        IntPtr screen = GetDC(IntPtr.Zero), dc = CreateCompatibleDC(screen), bitmap = CreateCompatibleBitmap(screen, 48, 27), old = SelectObject(dc, bitmap);
        try
        {
            SetStretchBltMode(dc, 4);
            StretchBlt(dc, 0, 0, 48, 27, screen, 0, 0, GetSystemMetrics(0), GetSystemMetrics(1), 0x00CC0020);
            int most = 0;
            for (int y = 0; y < 27; y++) for (int x = 0; x < 48; x++) { uint p = GetPixel(dc, x, y); most = Math.Max(most, Math.Max((int)(p & 255), Math.Max((int)(p >> 8 & 255), (int)(p >> 16 & 255)))); }
            return most;
        }
        finally { SelectObject(dc, old); DeleteObject(bitmap); DeleteDC(dc); ReleaseDC(IntPtr.Zero, screen); }
    }

    const uint WM_CLOSE = 0x10, WM_APP = 0x8000;
    delegate IntPtr WndProc(IntPtr h, uint m, IntPtr w, IntPtr l);
    delegate IntPtr HookProc(int code, IntPtr w, IntPtr l);
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)] struct WNDCLASS { public uint style; public IntPtr proc; public int extra, extraWindow; public IntPtr instance, icon, cursor, background; public string? menu; public string name; }
    [StructLayout(LayoutKind.Sequential)] struct MSG { public IntPtr h; public uint m; public IntPtr w, l; public uint time; public int x, y; public uint more; }
    [StructLayout(LayoutKind.Sequential)] struct RAWINPUTDEVICE { public ushort page, usage; public uint flags; public IntPtr window; }
    [DllImport("user32", SetLastError = true)] static extern bool LockWorkStation();
    [DllImport("user32", CharSet = CharSet.Unicode, SetLastError = true, EntryPoint = "RegisterClassW")] static extern ushort RegisterClass(ref WNDCLASS c);
    [DllImport("user32", CharSet = CharSet.Unicode, SetLastError = true, EntryPoint = "CreateWindowExW")] static extern IntPtr CreateWindowEx(uint ex, string cls, string title, uint style, int x, int y, int w, int h, IntPtr parent, IntPtr menu, IntPtr instance, IntPtr p);
    [DllImport("user32")] static extern bool DestroyWindow(IntPtr h);
    [DllImport("user32", EntryPoint = "DefWindowProcW")] static extern IntPtr DefWindowProc(IntPtr h, uint m, IntPtr w, IntPtr l);
    [DllImport("user32", EntryPoint = "GetMessageW")] static extern int GetMessage(out MSG m, IntPtr h, uint a, uint b);
    [DllImport("user32", EntryPoint = "DispatchMessageW")] static extern IntPtr DispatchMessage(ref MSG m);
    [DllImport("user32", EntryPoint = "PostMessageW")] static extern bool PostMessage(IntPtr h, uint m, IntPtr w, IntPtr l);
    [DllImport("user32")] static extern void PostQuitMessage(int code);
    [DllImport("user32")] static extern IntPtr SetTimer(IntPtr h, IntPtr id, uint ms, IntPtr f);
    [DllImport("user32", SetLastError = true)] static extern bool SetLayeredWindowAttributes(IntPtr h, uint key, byte alpha, uint flags);
    [DllImport("user32", SetLastError = true)] static extern bool SetWindowDisplayAffinity(IntPtr h, uint a);
    [DllImport("user32", SetLastError = true)] static extern bool GetWindowDisplayAffinity(IntPtr h, out uint a);
    [DllImport("user32")] static extern bool SetWindowPos(IntPtr h, IntPtr after, int x, int y, int w, int hh, uint flags);
    [DllImport("user32")] static extern int GetSystemMetrics(int i);
    [DllImport("user32", SetLastError = true, EntryPoint = "SetWindowsHookExW")] static extern IntPtr SetWindowsHookEx(int id, HookProc proc, IntPtr mod, uint thread);
    [DllImport("user32")] static extern bool UnhookWindowsHookEx(IntPtr hook);
    [DllImport("user32")] static extern IntPtr CallNextHookEx(IntPtr hook, int code, IntPtr w, IntPtr l);
    [DllImport("user32", SetLastError = true)] static extern bool RegisterRawInputDevices(RAWINPUTDEVICE[] d, uint n, int size);
    [DllImport("kernel32", CharSet = CharSet.Unicode, EntryPoint = "GetModuleHandleW")] static extern IntPtr GetModuleHandle(string? name);
    [DllImport("magnification")] static extern bool MagInitialize();
    [DllImport("magnification")] static extern bool MagUninitialize();
    [DllImport("magnification")] static extern bool MagShowSystemCursor(bool show);
    [DllImport("magnification")] static extern bool MagSetFullscreenColorEffect([In] float[] m);
    [DllImport("magnification")] static extern bool MagGetFullscreenColorEffect([Out] float[] m);
    [DllImport("dwmapi")] static extern int DwmFlush();
    [DllImport("user32")] static extern IntPtr GetDC(IntPtr h);
    [DllImport("user32")] static extern int ReleaseDC(IntPtr h, IntPtr dc);
    [DllImport("gdi32")] static extern IntPtr GetStockObject(int i);
    [DllImport("gdi32")] static extern IntPtr CreateCompatibleDC(IntPtr dc);
    [DllImport("gdi32")] static extern IntPtr CreateCompatibleBitmap(IntPtr dc, int w, int h);
    [DllImport("gdi32")] static extern bool DeleteDC(IntPtr dc);
    [DllImport("gdi32")] static extern IntPtr SelectObject(IntPtr dc, IntPtr o);
    [DllImport("gdi32")] static extern bool DeleteObject(IntPtr o);
    [DllImport("gdi32")] static extern int SetStretchBltMode(IntPtr dc, int mode);
    [DllImport("gdi32")] static extern uint GetPixel(IntPtr dc, int x, int y);
    [DllImport("gdi32")] static extern bool StretchBlt(IntPtr to, int x, int y, int w, int h, IntPtr from, int fx, int fy, int fw, int fh, uint how);
}
