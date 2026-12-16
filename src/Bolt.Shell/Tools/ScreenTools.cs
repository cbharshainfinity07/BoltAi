using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Runtime.InteropServices;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Bolt.Shell.Island;
using Bolt.Shell.Sense;
using Serilog;

namespace Bolt.Shell.Tools;

/// <summary>
/// M5 vision fallback, for apps that don't share their buttons with Windows (UI Automation). A picture of ONE app
/// window (never the whole screen) goes to the user's Groq vision model, and only after Bolt asks "Send a picture of X
/// to the AI?" and hears yes, every time (decided by the user, 2026-12-08). Windows about passwords or banking are
/// never pictured. The picture is kept in memory only and never saved.
/// </summary>
public static class ScreenTools
{
    public static IEnumerable<ITool> All() => [new LookAtWindow(), new ClickOnScreen()];

    static readonly ToolParam AppParam = new("app", "App name; empty means the window in front");

    /// <summary>Windows never pictured: their title or program is about passwords, banking or payments.</summary>
    static readonly Regex Private = new(@"\b(passwords?|password manager|bitwarden|1password|lastpass|keepass|dashlane|credential|sign[- ]?in|log[- ]?in|bank|banking|net ?banking|paypal|paytm|phonepe|google pay|gpay|upi|wallet|checkout|payment|aadhaar)\b",
        RegexOptions.IgnoreCase);

    static readonly Regex Money = new(@"\b(pay|buy|purchase|checkout|check out|place (your )?order|order now|add to cart|transfer|donate)\b", RegexOptions.IgnoreCase);
    static readonly Regex AskFirst = new(@"\b(send|delete|remove|erase|discard|post|publish|share|submit|confirm|accept|agree|allow|install|uninstall|sign ?out|log ?out|reset|format|block|report|call|forward)\b",
        RegexOptions.IgnoreCase);

    static async Task<AppWindow?> Target(ToolCall c, ToolContext ctx) => await ctx.Ui.InvokeAsync(() =>
        c.Arg("app") is { Length: > 0 } a ? WindowTools.Find(a) : WindowTools.Windows().FirstOrDefault());

    static string AppName(AppWindow w) => w.App.Length > 0 ? w.App : w.Title;

    static ToolResult? Refuse(AppWindow? w, ToolCall c)
    {
        if (w is null) return c.Arg("app") is { Length: > 0 } a ? ToolResult.Fail($"{a} isn't open") : ToolResult.Fail("No app window is open");
        if (Private.IsMatch(w.Title) || Private.IsMatch(w.App) || Private.IsMatch(w.Exe))
            return ToolResult.Fail("I don't send pictures of that window", "It looks like passwords, banking or payments");
        if (IsIconic(w.Hwnd)) return ToolResult.Fail($"{AppName(w)} is minimized", "Bring it back first");
        return null;
    }

    // ------------------------------------------------------------------ look

    sealed class LookAtWindow : IRiskyTool
    {
        public string Name => "look_at_window";
        public string Description => "Look at a picture of one app window to answer a question about what it shows, when list_controls can't (the app doesn't share its contents, or it's an image, video or game). Bolt asks the user before every picture.";
        public IReadOnlyList<ToolParam> Params => [new("question", "What to find out, e.g. \"what's the error message\"", Required: true), AppParam];
        public Risk RiskOf(ToolCall c) => Risk.Risky;
        public Task<ToolResult> RunAsync(ToolCall c, ToolContext ctx) => Task.FromResult(ToolResult.Fail("That needs your OK"));

        public async Task<(ToolResult? Problem, Prepared? Plan)> PrepareAsync(ToolCall c, ToolContext ctx)
        {
            var w = await Target(c, ctx);
            if (Refuse(w, c) is { } no) return (no, null);
            string app = AppName(w!), question = c.Arg("question").Length > 0 ? c.Arg("question") : "What does this window show?";
            return (null, new Prepared($"Send a picture of {app} to the AI?", "Only this window, to Groq, once", () => ScreenGlow.During(ctx.Ui, w!.Hwnd, async () =>
            {
                var shot = await Capture(w!, ctx);
                if (shot is null) return ToolResult.Fail($"Couldn't take a picture of {app}");
                var (text, problem) = await Planner.VisionAsync(
                    $"This is a screenshot of the \"{app}\" window on the user's PC. {question} " +
                    "Answer in one to three short plain sentences for a voice assistant, from what is visible only. " +
                    "Don't read out passwords, card numbers or codes even if visible.", shot.Jpeg, CancellationToken.None);
                return text is null ? ToolResult.Fail("The AI couldn't look", problem) : new ToolResult(true, Planner.Speakable(text), app);
            })));
        }
    }

    // ------------------------------------------------------------------ click

    sealed class ClickOnScreen : IRiskyTool
    {
        public string Name => "click_on_screen";
        public string Description => "Click something in an app window by describing it, using a picture of that window, when press_button can't find it (the app doesn't share its buttons). Bolt asks the user before every picture. Never for payments.";
        public IReadOnlyList<ToolParam> Params => [new("target", "What to click, e.g. \"the search box\", \"the blue Next button\"", Required: true), AppParam];
        public Risk RiskOf(ToolCall c) => Risk.Risky;
        public Task<ToolResult> RunAsync(ToolCall c, ToolContext ctx) => Task.FromResult(ToolResult.Fail("That needs your OK"));

        public async Task<(ToolResult? Problem, Prepared? Plan)> PrepareAsync(ToolCall c, ToolContext ctx)
        {
            string target = c.Arg("target");
            if (Money.IsMatch(target)) return (ToolResult.Fail("I won't press payment buttons", "Please do that one yourself"), null);
            var w = await Target(c, ctx);
            if (Refuse(w, c) is { } no) return (no, null);
            string app = AppName(w!);
            return (null, new Prepared($"Send a picture of {app} to the AI and click “{target}”?", "Only this window, to Groq, once", () => ScreenGlow.During(ctx.Ui, w!.Hwnd, async () =>
            {
                var shot = await Capture(w!, ctx);
                if (shot is null) return ToolResult.Fail($"Couldn't take a picture of {app}");
                var (text, problem) = await Planner.VisionAsync(
                    $"Find this in the screenshot: {target}. Reply with JSON only, no other text: " +
                    "{\"found\": true or false, \"x\": center x, \"y\": center y, \"label\": the text or a short description of what is there}. " +
                    "x and y are from 0 to 1000 relative to the image: 0,0 is the top-left corner and 1000,1000 the bottom-right.",
                    shot.Jpeg, CancellationToken.None);
                if (text is null) return ToolResult.Fail("The AI couldn't look", problem);
                Log.Information("Tool click_on_screen: the AI said {Text}", text);
                var spot = ReadSpot(text);
                if (spot is null || !spot.Value.Found) return ToolResult.Fail($"I couldn't see “{target}” in {app}");
                var (x, y, label) = (spot.Value.X / 1000 * shot.Width, spot.Value.Y / 1000 * shot.Height, spot.Value.Label);   // 0–1000 grid → picture pixels
                if (x < 0 || y < 0 || x >= shot.Width || y >= shot.Height) return ToolResult.Fail($"I couldn't see “{target}” in {app}", "The AI pointed outside the window");
                if (Money.IsMatch(label)) return ToolResult.Fail("I won't press payment buttons", "Please do that one yourself");
                // the user agreed to click "the blue button"; if it turns out to be "Send", ask again
                if (AskFirst.IsMatch(label) && !AskFirst.IsMatch(target) && (ctx.Confirm is null || !await ctx.Confirm($"It's “{label}”. Click it?", "It may send, delete or confirm something")))
                    return ToolRegistry.Declined;
                int sx = shot.Left + (int)Math.Round(x / shot.Scale), sy = shot.Top + (int)Math.Round(y / shot.Scale);
                // the model's point is rough (it said x=300 for Calculator's 5, which sits at 500 — the 4, 2026-12-08):
                // if the app shares a button with the name it read, click that button's real centre
                if (await UiTools.Locate(w!.Hwnd, label) is { } real)
                {
                    Log.Information("Tool click_on_screen: snapped to {Name} ({Dx},{Dy} px from the AI's point)", real.Name, real.X - sx, real.Y - sy);
                    (sx, sy) = (real.X, real.Y);
                }
                bool front = await ctx.Ui.InvokeAsync(() => WindowFront.Activate(w!.Hwnd));
                await Task.Delay(300);   // a window just brought to the front can miss a click that comes too soon
                if (!front || GetForegroundWindow() != w!.Hwnd && !SameApp(w.Hwnd)) return ToolResult.Fail($"{app} isn't in front", "Nothing was clicked");
                Click(sx, sy);
                Log.Information("Tool click_on_screen: clicked {Label} at {X},{Y}", label, sx, sy);
                return new ToolResult(true, $"Clicked {(label.Length > 0 ? label : target)}", app);
            })));
        }

        static (bool Found, double X, double Y, string Label)? ReadSpot(string text)
        {
            var m = Regex.Match(text, @"\{[\s\S]*\}");
            if (!m.Success) return null;
            try
            {
                var o = JsonNode.Parse(m.Value);
                bool found = o?["found"]?.GetValue<bool>() ?? false;
                double x = o?["x"]?.GetValue<double>() ?? -1, y = o?["y"]?.GetValue<double>() ?? -1;
                return (found, x, y, o?["label"]?.ToString() ?? "");
            }
            catch (Exception) { Log.Information("Tool click_on_screen: the AI's answer wasn't JSON: {Text}", text); return null; }
        }
    }

    // ------------------------------------------------------------------ picture and click

    /// <summary>A JPEG of the window (at most 1280 px wide), where it is on screen, and how much it was shrunk.</summary>
    sealed record Shot(byte[] Jpeg, int Width, int Height, int Left, int Top, double Scale);

    static async Task<Shot?> Capture(AppWindow w, ToolContext ctx) => await Task.Run(() =>
    {
        try
        {
            if (!GetWindowRect(w.Hwnd, out var r) || r.Right - r.Left < 10 || r.Bottom - r.Top < 10) return null;
            int width = r.Right - r.Left, height = r.Bottom - r.Top;
            using var full = new Bitmap(width, height, PixelFormat.Format24bppRgb);
            using (var g = Graphics.FromImage(full))
            {
                IntPtr dc = g.GetHdc();
                bool ok = PrintWindow(w.Hwnd, dc, 2);   // PW_RENDERFULLCONTENT: also browsers and other GPU-drawn windows
                g.ReleaseHdc(dc);
                if (!ok) return null;
            }
            double scale = Math.Min(1.0, 1280.0 / width);
            int sw = Math.Max(1, (int)(width * scale)), sh = Math.Max(1, (int)(height * scale));
            using var small = new Bitmap(sw, sh, PixelFormat.Format24bppRgb);
            using (var g = Graphics.FromImage(small))
            {
                g.InterpolationMode = System.Drawing.Drawing2D.InterpolationMode.HighQualityBilinear;
                g.DrawImage(full, 0, 0, sw, sh);
            }
            using var ms = new MemoryStream();
            var jpeg = ImageCodecInfo.GetImageEncoders().First(e => e.FormatID == ImageFormat.Jpeg.Guid);
            using var p = new EncoderParameters(1);
            p.Param[0] = new EncoderParameter(Encoder.Quality, 75L);
            small.Save(ms, jpeg, p);
            return new Shot(ms.ToArray(), sw, sh, r.Left, r.Top, scale);
        }
        catch (Exception ex) { Log.Warning(ex, "Screen: capture failed"); return null; }
    });

    static bool SameApp(IntPtr hwnd)
    {
        GetWindowThreadProcessId(GetForegroundWindow(), out uint a);
        GetWindowThreadProcessId(hwnd, out uint b);
        return a != 0 && a == b;
    }

    /// <summary>Moves the pointer there, clicks once, and puts the pointer back where the user had it.</summary>
    static void Click(int x, int y)
    {
        GetCursorPos(out var was);
        SetCursorPos(x, y);
        Thread.Sleep(30);
        mouse_event(0x0002, 0, 0, 0, IntPtr.Zero);   // left down
        mouse_event(0x0004, 0, 0, 0, IntPtr.Zero);   // left up
        Thread.Sleep(30);
        SetCursorPos(was.X, was.Y);
    }

    [StructLayout(LayoutKind.Sequential)] struct RECT { public int Left, Top, Right, Bottom; }
    [StructLayout(LayoutKind.Sequential)] struct POINT { public int X, Y; }
    [DllImport("user32")] static extern bool GetWindowRect(IntPtr h, out RECT r);
    [DllImport("user32")] static extern bool PrintWindow(IntPtr h, IntPtr dc, uint flags);
    [DllImport("user32")] static extern bool IsIconic(IntPtr h);
    [DllImport("user32")] static extern IntPtr GetForegroundWindow();
    [DllImport("user32")] static extern uint GetWindowThreadProcessId(IntPtr h, out uint pid);
    [DllImport("user32")] static extern bool SetCursorPos(int x, int y);
    [DllImport("user32")] static extern bool GetCursorPos(out POINT p);
    [DllImport("user32")] static extern void mouse_event(uint flags, int dx, int dy, uint data, IntPtr extra);
}
