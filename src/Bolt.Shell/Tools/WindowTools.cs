using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using Bolt.Shell.Sense;
using Serilog;

namespace Bolt.Shell.Tools;

/// <summary>An open app window: its handle, title, and the app's name ("Google Chrome", from the program's description).</summary>
public sealed record AppWindow(IntPtr Hwnd, string Title, string App, string Exe);

/// <summary>
/// M1 window tools: switch to an app, minimize / maximize / restore / snap a window, show the desktop and bring the
/// windows back. "This window" means the app in front (Bolt's island never takes the focus).
/// </summary>
public static class WindowTools
{
    public static IEnumerable<ITool> All() =>
    [
        new SwitchTo(),
        new Arrange("minimize_window", "Minimize a window (the one in front, or the named app's).", "minimize"),
        new Arrange("maximize_window", "Maximize a window (the one in front, or the named app's).", "maximize"),
        new Arrange("restore_window", "Restore a minimized or maximized window to normal size.", "restore"),
        new Arrange("snap_window", "Snap a window to the left or right half of the screen.", "snap"),
        new Desktop("show_desktop", "Minimize every window to show the desktop.", undo: false),
        new Desktop("restore_windows", "Bring back the windows that show_desktop minimized.", undo: true),
        new ListWindows(),
    ];

    static readonly ToolParam AppParam = new("app", "App name, e.g. \"Chrome\", \"Word\", \"Spotify\"; empty means the window in front");

    /// <summary>Open app windows, front-most first (Windows lists them in z-order).</summary>
    public static List<AppWindow> Windows()
    {
        var list = new List<AppWindow>();
        uint me = (uint)Environment.ProcessId;
        EnumWindows((h, _) =>
        {
            if (!WindowFront.IsAppWindow(h) && !(IsIconic(h) && IsWindowVisible(h) && GetWindow(h, GW_OWNER) == IntPtr.Zero)) return true;
            if (DwmGetWindowAttribute(h, DWMWA_CLOAKED, out int cloaked, 4) == 0 && cloaked != 0) return true;   // other desktops, suspended apps
            GetWindowThreadProcessId(h, out uint pid);
            if (pid == me) return true;
            string title = WindowFront.Title(h);
            if (title.Length == 0 || title is "Program Manager") return true;
            var (app, exe) = Describe(pid);
            // Store apps (Calculator, Settings) all run in ApplicationFrameHost: their title is the app's name
            if (exe.Equals("ApplicationFrameHost", StringComparison.OrdinalIgnoreCase)) app = title;
            list.Add(new AppWindow(h, title, app, exe));
            return true;
        }, IntPtr.Zero);
        return list;
    }

    static readonly Dictionary<uint, (string, string)> Names = [];

    static (string App, string Exe) Describe(uint pid)
    {
        if (Names.TryGetValue(pid, out var known)) return known;
        string exe = "", app = "";
        try
        {
            using var p = Process.GetProcessById((int)pid);
            exe = p.ProcessName;
            app = Regex.Replace((p.MainModule?.FileVersionInfo.FileDescription ?? "").Trim(), @"\.exe$", "", RegexOptions.IgnoreCase);
        }
        catch { /* elevated or exited: the exe name is enough */ }
        if (app.Length == 0 || app.Length > 40) app = exe;
        return Names[pid] = (app, exe);
    }

    /// <summary>The window of the app the user named ("chrome", "word", "vs code", "the notepad").</summary>
    public static AppWindow? Find(string spoken, bool titles = true)
    {
        string s = Regex.Replace(spoken.ToLowerInvariant(), @"^(the|my)\s+|\s+(app|window|application)$", "").Trim();
        // the AI copies names from titles: "Adobe Acrobat (64-bit)", "notepad.exe" (2026-12-08)
        s = Regex.Replace(s, @"\s*\([^)]*\)|\.exe$", "").Trim();
        if (s.Length == 0) return null;
        var alias = new Dictionary<string, string>
        {
            ["vs code"] = "code", ["vscode"] = "code", ["visual studio code"] = "code", ["word"] = "winword", ["excel"] = "excel",
            ["powerpoint"] = "powerpnt", ["file explorer"] = "explorer", ["explorer"] = "explorer", ["files"] = "explorer",
            ["edge"] = "msedge", ["terminal"] = "windowsterminal", ["settings"] = "systemsettings", ["whatsapp"] = "whatsapp",
        };
        string? exeWanted = alias.GetValueOrDefault(s);
        var all = Windows();
        int Score(AppWindow w)
        {
            string app = w.App.ToLowerInvariant(), exe = w.Exe.ToLowerInvariant(), title = w.Title.ToLowerInvariant();
            if (exeWanted is not null && exe == exeWanted) return 5;
            if (app == s || exe == s) return 5;
            if (Regex.IsMatch(app, $@"\b{Regex.Escape(s)}\b") || exe.StartsWith(s)) return 4;
            if (titles && Regex.IsMatch(title, $@"\b{Regex.Escape(s)}\b")) return 2;   // "switch to the budget sheet"
            return 0;
        }
        return all.Select(w => (w, score: Score(w))).Where(x => x.score > 0).OrderByDescending(x => x.score).Select(x => x.w).FirstOrDefault();
    }

    /// <summary>The window in front (not Bolt's own).</summary>
    public static AppWindow? Front()
    {
        IntPtr h = GetForegroundWindow();
        return Windows().FirstOrDefault(w => w.Hwnd == h) ?? Windows().FirstOrDefault(w => !IsIconic(w.Hwnd));
    }

    static string Short(AppWindow w) => w.App.Length > 0 ? w.App : w.Title;

    sealed class SwitchTo : ITool
    {
        public string Name => "switch_to";
        public string Description => "Bring an open app's window to the front (\"switch to Chrome\"). Fails if the app isn't open; use open_app then.";
        public IReadOnlyList<ToolParam> Params => [AppParam with { Required = true }];
        public Risk RiskOf(ToolCall c) => Risk.Safe;

        public Task<ToolResult> RunAsync(ToolCall c, ToolContext ctx) => ctx.Ui.InvokeAsync(() =>
        {
            var w = Find(c.Arg("app"));
            if (w is null) return ToolResult.Fail($"{c.Arg("app")} isn't open", "notopen");
            return WindowFront.Activate(w.Hwnd) ? new ToolResult(true, $"Switched to {Short(w)}", Clip(w.Title))
                                                : ToolResult.Fail($"Windows didn't let me switch to {Short(w)}", Clip(w.Title));
        }).Task;
    }

    sealed class Arrange(string name, string description, string action) : ITool
    {
        public string Name => name;
        public string Description => description;
        public IReadOnlyList<ToolParam> Params => action == "snap"
            ? [AppParam, new("side", "Which half of the screen", Required: true, Choices: ["left", "right"])]
            : [AppParam];
        public Risk RiskOf(ToolCall c) => Risk.Safe;

        public async Task<ToolResult> RunAsync(ToolCall c, ToolContext ctx)
        {
            string spoken = c.Arg("app");
            var w = await ctx.Ui.InvokeAsync(() => spoken.Length > 0 && !Regex.IsMatch(spoken, @"^(this|it|the current|current|that)( window| app)?$") ? Find(spoken) : Front());
            if (w is null) return ToolResult.Fail(spoken.Length > 0 ? $"{spoken} isn't open" : "No window to change");
            switch (action)
            {
                case "minimize": ShowWindow(w.Hwnd, SW_MINIMIZE); return Check(!IsIconic(w.Hwnd) ? null : $"Minimized {Short(w)}", w);
                case "maximize":
                    await ctx.Ui.InvokeAsync(() => WindowFront.Activate(w.Hwnd));
                    ShowWindow(w.Hwnd, SW_MAXIMIZE);
                    await Task.Delay(150);
                    return Check(IsZoomed(w.Hwnd) ? $"Maximized {Short(w)}" : null, w);
                case "restore":
                    ShowWindow(w.Hwnd, SW_RESTORE);
                    await ctx.Ui.InvokeAsync(() => WindowFront.Activate(w.Hwnd));
                    return new(true, $"Restored {Short(w)}");
                default:   // snap: Windows' own Win+Left / Win+Right, sent only after the window is really in front
                {
                    string side = c.Arg("side").ToLowerInvariant() == "right" ? "right" : "left";
                    bool front = await ctx.Ui.InvokeAsync(() => WindowFront.Activate(w.Hwnd));
                    if (!front) return ToolResult.Fail($"Windows didn't let me move {Short(w)}");
                    if (IsZoomed(w.Hwnd)) { ShowWindow(w.Hwnd, SW_RESTORE); await Task.Delay(150); }
                    if (GetForegroundWindow() != w.Hwnd) return ToolResult.Fail($"{Short(w)} lost the focus", "Nothing was sent");
                    // Windows may then offer Snap Assist (pick a window for the other half); Esc is never sent for it,
                    // since Esc would reach whatever app is in front.
                    Keyboard.Press(Keyboard.LWIN, side == "right" ? Keyboard.RIGHT : Keyboard.LEFT);
                    return new(true, $"{Short(w)} on the {side}");
                }
            }
        }

        static ToolResult Check(string? done, AppWindow w) => done is null ? ToolResult.Fail($"{Short(w)} didn't change") : new(true, done);
    }

    sealed class Desktop(string name, string description, bool undo) : ITool
    {
        public string Name => name;
        public string Description => description;
        public IReadOnlyList<ToolParam> Params => [];
        public Risk RiskOf(ToolCall c) => Risk.Safe;

        public Task<ToolResult> RunAsync(ToolCall c, ToolContext ctx) => ctx.Ui.InvokeAsync(() =>
        {
            var t = Type.GetTypeFromProgID("Shell.Application");
            if (t is null) return ToolResult.Fail("Windows shell isn't available");
            dynamic shell = Activator.CreateInstance(t)!;
            try
            {
                if (undo) shell.UndoMinimizeALL(); else shell.MinimizeAll();
            }
            finally { Marshal.FinalReleaseComObject(shell); }
            return new ToolResult(true, undo ? "Windows are back" : "Showing the desktop");
        }).Task;
    }

    sealed class ListWindows : ITool
    {
        public string Name => "list_windows";
        public string Description => "List the open app windows (app name and title), front-most first.";
        public IReadOnlyList<ToolParam> Params => [];
        public Risk RiskOf(ToolCall c) => Risk.Safe;

        public Task<ToolResult> RunAsync(ToolCall c, ToolContext ctx) => ctx.Ui.InvokeAsync(() =>
        {
            var w = Windows();
            var apps = w.Select(Short).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            string names = apps.Count == 0 ? "" : apps.Count == 1 ? apps[0] : apps.Count <= 6 ? $"{string.Join(", ", apps[..^1])} and {apps[^1]}" : $"{string.Join(", ", apps[..5])} and {apps.Count - 5} more apps";
            return new ToolResult(true, w.Count == 0 ? "No windows are open" : $"{w.Count} window{(w.Count == 1 ? "" : "s")} open: {names}", string.Join(" · ", w.Take(12).Select(x => $"{Short(x)}: {Clip(x.Title)}")));
        }).Task;
    }

    static string Clip(string s) => s.Length <= 60 ? s : s[..57] + "…";

    const int SW_MINIMIZE = 6, SW_MAXIMIZE = 3, SW_RESTORE = 9, GW_OWNER = 4, DWMWA_CLOAKED = 14;
    delegate bool EnumProc(IntPtr h, IntPtr l);
    [DllImport("user32")] static extern bool EnumWindows(EnumProc proc, IntPtr l);
    [DllImport("user32")] static extern bool ShowWindow(IntPtr h, int cmd);
    [DllImport("user32")] static extern bool IsIconic(IntPtr h);
    [DllImport("user32")] static extern bool IsZoomed(IntPtr h);
    [DllImport("user32")] static extern bool IsWindowVisible(IntPtr h);
    [DllImport("user32")] static extern IntPtr GetWindow(IntPtr h, int cmd);
    [DllImport("user32")] static extern IntPtr GetForegroundWindow();
    [DllImport("user32")] static extern uint GetWindowThreadProcessId(IntPtr h, out uint pid);
    [DllImport("dwmapi")] static extern int DwmGetWindowAttribute(IntPtr h, int attr, out int value, int size);
}

/// <summary>Presses a key combination (all down, then all up) in the window in front.</summary>
public static class Keyboard
{
    public const ushort LWIN = 0x5B, LEFT = 0x25, RIGHT = 0x27, UP = 0x26, DOWN = 0x28;

    public static void Press(params ushort[] keys)
    {
        if (keys.Length == 0) return;
        var list = keys.Select(k => Key(k, false)).Concat(keys.Reverse().Select(k => Key(k, true))).ToArray();
        if (SendInput((uint)list.Length, list, Marshal.SizeOf<INPUT>()) != list.Length)
            Log.Warning("Keyboard: Windows blocked the key presses ({Error})", Marshal.GetLastWin32Error());
    }

    static INPUT Key(ushort vk, bool up) => new()
    {
        type = 1,
        u = new InputUnion { ki = new KEYBDINPUT { wVk = vk, dwFlags = (up ? 2u : 0u) | (vk is LEFT or RIGHT or UP or DOWN ? 1u : 0u) } },
    };

    /// <summary>Types text into the window in front as Unicode characters (any language, no keyboard layout needed).</summary>
    public static bool Type(string text)
    {
        foreach (var chunk in text.Chunk(200))
        {
            var list = chunk.SelectMany(c => new[] { Uni(c, false), Uni(c, true) }).ToArray();
            if (SendInput((uint)list.Length, list, Marshal.SizeOf<INPUT>()) != list.Length)
            {
                Log.Warning("Keyboard: Windows blocked typing ({Error})", Marshal.GetLastWin32Error());
                return false;
            }
        }
        return true;
    }

    static INPUT Uni(char c, bool up) => new()
    {
        type = 1,
        u = new InputUnion { ki = new KEYBDINPUT { wScan = c, dwFlags = 4u | (up ? 2u : 0u) } },   // KEYEVENTF_UNICODE
    };

    /// <summary>One mouse event, as Windows numbers them (MOUSEEVENTF).</summary>
    public static void Mouse(uint what, int x = 0, int y = 0, int data = 0) =>
        SendInput(1, [new INPUT { type = 0, u = new InputUnion { mi = new MOUSEINPUT { dx = x, dy = y, mouseData = (uint)data, dwFlags = what } } }], Marshal.SizeOf<INPUT>());

    /// <summary>A mouse input that moves nothing and clicks nothing: counts as user input for Windows' foreground lock.</summary>
    public static void EmptyMouseInput() => SendInput(1, [new INPUT { type = 0 }], Marshal.SizeOf<INPUT>());

    [StructLayout(LayoutKind.Sequential)] struct INPUT { public uint type; public InputUnion u; }
    [StructLayout(LayoutKind.Explicit)] struct InputUnion { [FieldOffset(0)] public MOUSEINPUT mi; [FieldOffset(0)] public KEYBDINPUT ki; }
    [StructLayout(LayoutKind.Sequential)] struct MOUSEINPUT { public int dx, dy; public uint mouseData, dwFlags, time; public IntPtr extra; }
    [StructLayout(LayoutKind.Sequential)] struct KEYBDINPUT { public ushort wVk, wScan; public uint dwFlags, time; public IntPtr extra; }
    [DllImport("user32", SetLastError = true)] static extern uint SendInput(uint n, INPUT[] inputs, int size);
}
