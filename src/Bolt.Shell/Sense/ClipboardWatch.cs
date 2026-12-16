using System.Runtime.InteropServices;
using Bolt.Shell.Core;
using Serilog;
using static Bolt.Shell.Native.Win32;

namespace Bolt.Shell.Sense;

/// <summary>One copied text. Hidden = looks like a code or bank text, so the island shows it masked.</summary>
public sealed record ClipItem(DateTime Time, string Text, bool Hidden);

/// <summary>
/// Clipboard history (text only). Opt-in, like Windows' own. Event-driven: Windows sends WM_CLIPBOARDUPDATE to the
/// island window only while this is on; while off the listener is removed and the list is emptied.
/// Kept in memory only. Copies that apps mark as private (password managers) are skipped, and the text is never logged.
/// </summary>
public sealed class ClipboardWatch
{
    public const int Max = 25, MaxChars = 20_000;
    static readonly uint FmtExclude = RegisterClipboardFormat("ExcludeClipboardContentFromMonitorProcessing");
    static readonly uint FmtIgnore = RegisterClipboardFormat("Clipboard Viewer Ignore");
    static readonly uint FmtHistory = RegisterClipboardFormat("CanIncludeInClipboardHistory");

    readonly List<ClipItem> _items = new();
    IntPtr _hwnd;
    public bool On { get; private set; }
    public IReadOnlyList<ClipItem> Items => _items;
    public event Action? Changed;

    public void Enable(IntPtr hwnd, bool on)
    {
        if (on == On) return;
        _hwnd = hwnd;
        if (on)
        {
            On = AddClipboardFormatListener(hwnd);
            Log.Information(On ? "Clipboard history: listening (event-driven)" : "Clipboard history: listener failed ({Err})", Marshal.GetLastWin32Error());
        }
        else
        {
            RemoveClipboardFormatListener(hwnd);
            On = false;
            _items.Clear();
            Log.Information("Clipboard history: off, list cleared");
            Changed?.Invoke();
        }
    }

    public void Clear() { _items.Clear(); Changed?.Invoke(); }

    /// <summary>WM_CLIPBOARDUPDATE. The copying app may still hold the clipboard for a moment, so retry briefly.</summary>
    public async void OnUpdate()
    {
        if (!On) return;
        for (int i = 0; i < 4; i++)
        {
            if (TryRead(out var text))
            {
                if (text is not null) Add(text);
                return;
            }
            await Task.Delay(40);
        }
        Log.Debug("Clipboard history: clipboard busy, skipped one copy");
    }

    void Add(string text)
    {
        if (string.IsNullOrWhiteSpace(text)) return;
        if (text.Length > MaxChars) text = text[..MaxChars];
        _items.RemoveAll(c => c.Text == text);   // copying something again moves it to the top
        _items.Insert(0, new ClipItem(DateTime.Now, text, NotifySense.IsSensitive(text)));
        if (_items.Count > Max) _items.RemoveRange(Max, _items.Count - Max);
        Log.Debug("Clipboard history: {N} item(s)", _items.Count);
        Changed?.Invoke();
    }

    /// <summary>False = couldn't open the clipboard (try again). text = null when there's nothing to keep.</summary>
    bool TryRead(out string? text)
    {
        text = null;
        if (!OpenClipboard(_hwnd)) return false;
        try
        {
            if (IsClipboardFormatAvailable(FmtExclude) || IsClipboardFormatAvailable(FmtIgnore)) return true;   // private copy
            if (IsClipboardFormatAvailable(FmtHistory) && ReadDword(FmtHistory) == 0) return true;            // app said "not for history"
            if (!IsClipboardFormatAvailable(CF_UNICODETEXT)) return true;                                     // images, files: not yet
            var h = GetClipboardData(CF_UNICODETEXT);
            if (h == IntPtr.Zero) return true;
            var p = GlobalLock(h);
            if (p == IntPtr.Zero) return true;
            try
            {
                int max = (int)Math.Min((ulong)GlobalSize(h) / 2, (ulong)MaxChars + 1);
                text = Marshal.PtrToStringUni(p, max);
                int z = text.IndexOf('\0'); if (z >= 0) text = text[..z];
            }
            finally { GlobalUnlock(h); }
            return true;
        }
        finally { CloseClipboard(); }
    }

    static int? ReadDword(uint fmt)
    {
        var h = GetClipboardData(fmt);
        if (h == IntPtr.Zero) return null;
        var p = GlobalLock(h);
        if (p == IntPtr.Zero) return null;
        try { return Marshal.ReadInt32(p); } finally { GlobalUnlock(h); }
    }

    /// <summary>Puts an item back on the clipboard (it moves to the top when Windows reports the copy).</summary>
    public static bool CopyBack(string text)
    {
        for (int i = 0; i < 3; i++)
        {
            try { System.Windows.Clipboard.SetText(text); return true; }
            catch (COMException) { Thread.Sleep(30); }
        }
        Log.Warning("Clipboard history: couldn't set the clipboard");
        return false;
    }
}
