using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows.Threading;
using Serilog;

namespace Bolt.Shell.Sense;

/// <summary>
/// Voice commands for the web browser: tab keys (Ctrl+W, Ctrl+T, …) and opening a page in the browser the user is
/// already using. Keys go only to a browser window, and only once Windows confirms it is the foreground window, so a
/// Ctrl+W can never land in another app (where it might close a document).
/// </summary>
public static class Browser
{
    static readonly HashSet<string> Names = new(StringComparer.OrdinalIgnoreCase)
        { "chrome", "msedge", "firefox", "brave", "opera", "opera_gx", "vivaldi", "arc", "librewolf", "waterfox", "zen" };

    public readonly record struct Window(IntPtr Hwnd, string Exe, string Name);

    /// <summary>The browser the user is in: the foreground window if it is a browser, else the top-most browser window.</summary>
    public static Window? Find()
    {
        if (Describe(GetForegroundWindow()) is { } fg) return fg;
        Window? found = null;
        EnumWindows((h, _) =>   // top of the z-order first
        {
            if (!WindowFront.IsAppWindow(h)) return true;
            found = Describe(h);
            return found is null;
        }, IntPtr.Zero);
        return found;
    }

    static Window? Describe(IntPtr h)
    {
        if (h == IntPtr.Zero || !WindowFront.IsAppWindow(h)) return null;
        GetWindowThreadProcessId(h, out uint pid);
        try
        {
            using var p = Process.GetProcessById((int)pid);
            if (!Names.Contains(p.ProcessName)) return null;
            return new Window(h, p.MainModule?.FileName ?? "", p.ProcessName);
        }
        catch { return null; }
    }

    /// <summary>Brings the browser forward and presses the keys. Returns null when done, else why not.</summary>
    public static async Task<string?> Keys(params ushort[] keys)
    {
        if (Find() is not { } b) return "No browser window is open";
        if (GetForegroundWindow() != b.Hwnd)
        {
            if (!WindowFront.Activate(b.Hwnd)) return "Windows didn't let me switch to the browser";
            await Task.Delay(150);
        }
        if (GetForegroundWindow() != b.Hwnd) return "The browser isn't in front";   // never type into another app
        Press(keys);
        Log.Information("Browser: sent {Keys} to {Name}", string.Join("+", keys.Select(k => $"0x{k:X2}")), b.Name);
        return null;
    }

    /// <summary>
    /// Opens an https URL in the browser the user is using (a new tab in its window), or in the default browser if
    /// none is open. Returns null when started, else why not.
    /// </summary>
    public static async Task<string?> Open(string url, Dispatcher ui, bool personal = false)
    {
        if (!url.StartsWith("https://", StringComparison.Ordinal)) return "Only web pages can be opened";
        try
        {
            if (Find() is { Exe.Length: > 0 } b && File.Exists(b.Exe))
            {
                var psi = new ProcessStartInfo(b.Exe) { UseShellExecute = false };
                psi.ArgumentList.Add(url);   // a URL, never a flag: it starts with https://
                Process.Start(psi)?.Dispose();
                await Task.Delay(350);
                WindowFront.Activate(b.Hwnd);
                Log.Information("Browser: opened {Url} in {Name}", personal ? new Uri(url).Host : url, b.Name);
                return null;
            }
            _ = WindowFront.ExpectWindow("browser", ui);
            Process.Start(new ProcessStartInfo(url) { UseShellExecute = true })?.Dispose();
            Log.Information("Browser: opened {Url} in the default browser", personal ? new Uri(url).Host : url);
            return null;
        }
        catch (Exception ex) { Log.Warning(ex, "Browser: couldn't open {Url}", personal ? "a link" : url); return "The browser didn't start"; }
    }

    public const ushort CTRL = 0x11, SHIFT = 0x10, TAB = 0x09, F5 = 0x74, W = 0x57, T = 0x54;

    static void Press(ushort[] keys)
    {
        var list = new List<INPUT>();
        foreach (var k in keys) list.Add(Key(k, false));
        foreach (var k in keys.Reverse()) list.Add(Key(k, true));
        SendInput((uint)list.Count, list.ToArray(), Marshal.SizeOf<INPUT>());
    }

    static INPUT Key(ushort vk, bool up) => new() { type = 1, u = new InputUnion { ki = new KEYBDINPUT { wVk = vk, dwFlags = up ? 2u : 0u } } };

    [StructLayout(LayoutKind.Sequential)] struct INPUT { public uint type; public InputUnion u; }
    [StructLayout(LayoutKind.Explicit)] struct InputUnion { [FieldOffset(0)] public MOUSEINPUT mi; [FieldOffset(0)] public KEYBDINPUT ki; }
    [StructLayout(LayoutKind.Sequential)] struct MOUSEINPUT { public int dx, dy; public uint mouseData, dwFlags, time; public IntPtr extra; }
    [StructLayout(LayoutKind.Sequential)] struct KEYBDINPUT { public ushort wVk, wScan; public uint dwFlags, time; public IntPtr extra; }

    delegate bool EnumProc(IntPtr h, IntPtr l);
    [DllImport("user32")] static extern bool EnumWindows(EnumProc proc, IntPtr l);
    [DllImport("user32")] static extern IntPtr GetForegroundWindow();
    [DllImport("user32")] static extern uint GetWindowThreadProcessId(IntPtr h, out uint pid);
    [DllImport("user32", SetLastError = true)] static extern uint SendInput(uint n, INPUT[] inputs, int size);
}
