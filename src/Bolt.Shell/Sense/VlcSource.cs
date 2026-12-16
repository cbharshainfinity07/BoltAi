using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using Serilog;

namespace Bolt.Shell.Sense;

/// <summary>
/// VLC 3 for desktop doesn't publish to Windows media controls, so it is followed through Windows events instead:
/// - what's playing: VLC's window title ("Song - VLC media player"), via a WinEvent name-change hook
/// - playing or paused: VLC's audio stream going active/inactive (Core Audio session events)
/// - controls: play/pause, next and previous are sent to VLC as media-key app commands
/// VLC 3 exposes no artwork or position this way, so the island shows a music tile and no progress bar.
/// Must be created on the UI thread (the hook needs its message loop).
/// </summary>
internal sealed class VlcSource : IDisposable
{
    const string Suffix = " - VLC media player";
    const uint EVENT_OBJECT_DESTROY = 0x8001, EVENT_OBJECT_NAMECHANGE = 0x800C, WINEVENT_OUTOFCONTEXT = 0, WINEVENT_SKIPOWNPROCESS = 2;
    const int OBJID_WINDOW = 0;

    delegate void WinEventProc(IntPtr hook, uint ev, IntPtr hwnd, int idObject, int idChild, uint thread, uint time);
    [DllImport("user32")] static extern IntPtr SetWinEventHook(uint min, uint max, IntPtr mod, WinEventProc proc, uint pid, uint tid, uint flags);
    [DllImport("user32")] static extern bool UnhookWinEvent(IntPtr hook);
    [DllImport("user32", CharSet = CharSet.Unicode)] static extern int GetWindowText(IntPtr hwnd, StringBuilder sb, int max);
    [DllImport("user32")] static extern uint GetWindowThreadProcessId(IntPtr hwnd, out uint pid);
    [DllImport("user32")] static extern IntPtr GetAncestor(IntPtr hwnd, uint flags);
    [DllImport("user32")] static extern bool IsWindowVisible(IntPtr hwnd);
    [DllImport("user32")] static extern bool PostMessage(IntPtr hwnd, uint msg, IntPtr w, IntPtr l);
    delegate bool EnumProc(IntPtr hwnd, IntPtr l);
    [DllImport("user32")] static extern bool EnumWindows(EnumProc proc, IntPtr l);

    readonly WinEventProc _proc;   // kept alive for the native side
    readonly IntPtr _hookName, _hookDestroy;
    readonly AudioSessions? _audio;
    readonly Dictionary<uint, bool> _isVlc = new();
    IntPtr _hwnd; uint _pid;
    string _title = "";

    /// <summary>Raised (any thread) when what VLC is playing, or whether it plays, changed.</summary>
    public event Action? Changed;

    public VlcSource(AudioSessions? audio)
    {
        _audio = audio;
        _proc = OnWinEvent;
        _hookName = SetWinEventHook(EVENT_OBJECT_NAMECHANGE, EVENT_OBJECT_NAMECHANGE, IntPtr.Zero, _proc, 0, 0, WINEVENT_OUTOFCONTEXT | WINEVENT_SKIPOWNPROCESS);
        _hookDestroy = SetWinEventHook(EVENT_OBJECT_DESTROY, EVENT_OBJECT_DESTROY, IntPtr.Zero, _proc, 0, 0, WINEVENT_OUTOFCONTEXT | WINEVENT_SKIPOWNPROCESS);
        if (_audio is not null) _audio.Changed += (pid, _) => { if (pid == _pid && _pid != 0) Changed?.Invoke(); };
        EnumWindows((h, _) => { Consider(h); return true; }, IntPtr.Zero);   // VLC already open
    }

    /// <summary>Title of the item VLC has open, or empty.</summary>
    public string Title => _title;
    public bool Available => _hwnd != IntPtr.Zero && _title.Length > 0;
    public bool Playing => Available && (_audio?.IsActive(_pid) ?? true);

    void OnWinEvent(IntPtr hook, uint ev, IntPtr hwnd, int idObject, int idChild, uint thread, uint time)
    {
        if (idObject != OBJID_WINDOW || idChild != 0 || hwnd == IntPtr.Zero) return;
        if (ev == EVENT_OBJECT_DESTROY)
        {
            if (hwnd == _hwnd) { _hwnd = IntPtr.Zero; _pid = 0; _title = ""; Changed?.Invoke(); }
            return;
        }
        Consider(hwnd);
    }

    void Consider(IntPtr hwnd)
    {
        if (GetAncestor(hwnd, 2 /* GA_ROOT */) != hwnd) return;
        GetWindowThreadProcessId(hwnd, out uint pid);
        if (!IsVlc(pid)) return;
        var sb = new StringBuilder(512);
        GetWindowText(hwnd, sb, sb.Capacity);
        string t = sb.ToString();
        // the main window's title is "VLC media player" (nothing open) or "<item> - VLC media player"
        if (t != "VLC media player" && !t.EndsWith(Suffix, StringComparison.Ordinal)) return;
        if (!IsWindowVisible(hwnd) && _hwnd != hwnd) return;
        string item = t.EndsWith(Suffix, StringComparison.Ordinal) ? Clean(t[..^Suffix.Length]) : "";
        if (hwnd == _hwnd && item == _title) return;
        _hwnd = hwnd; _pid = pid; _title = item;
        Log.Information("VLC: {State}", item.Length > 0 ? $"\"{item}\"" : "nothing open");
        Changed?.Invoke();
    }

    /// <summary>VLC shows the file name when a file has no title tag: drop the extension.</summary>
    static string Clean(string s)
    {
        int dot = s.LastIndexOf('.');
        return dot > 0 && s.Length - dot <= 5 && !s[(dot + 1)..].Contains(' ') ? s[..dot] : s;
    }

    bool IsVlc(uint pid)
    {
        if (_isVlc.TryGetValue(pid, out bool v)) return v;
        try { using var p = Process.GetProcessById((int)pid); v = p.ProcessName.Equals("vlc", StringComparison.OrdinalIgnoreCase); }
        catch { v = false; }
        if (_isVlc.Count > 256) _isVlc.Clear();
        return _isVlc[pid] = v;
    }

    // WM_APPCOMMAND media commands; VLC maps them to its media-key hotkeys
    const uint WM_APPCOMMAND = 0x0319;
    void Send(int cmd) { if (_hwnd != IntPtr.Zero) PostMessage(_hwnd, WM_APPCOMMAND, _hwnd, (IntPtr)(cmd << 16)); }
    public void PlayPause() => Send(14);
    public void Next() => Send(11);
    public void Previous() => Send(12);

    public void Dispose()
    {
        if (_hookName != IntPtr.Zero) UnhookWinEvent(_hookName);
        if (_hookDestroy != IntPtr.Zero) UnhookWinEvent(_hookDestroy);
    }
}
