using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using System.Windows.Automation;
using Bolt.Shell.Island;
using Bolt.Shell.Sense;
using Serilog;

namespace Bolt.Shell.Tools;

/// <summary>
/// M4: working inside other apps with Windows UI Automation (the accessibility API screen readers use). List what's
/// in a window, press a button, type text into a field, press a key combination. No screenshots, no AI vision.
///
/// Safety: buttons that send, delete, post or confirm ask first; payment buttons and password fields are refused;
/// keys and text only go to the intended app, checked to be in front right before they're sent. Enter is never pressed
/// after typing, so nothing is sent by typing alone.
/// </summary>
public static class UiTools
{
    public static IEnumerable<ITool> All() => [new ListControls(), new PressButton(), new TypeText(), new PressKeys()];

    static readonly ToolParam AppParam = new("app", "App name, e.g. \"Calculator\", \"Notepad\", \"WhatsApp\"; empty means the window in front");

    /// <summary>Buttons that act for the user outside the PC or remove things: asked first.</summary>
    static readonly Regex AskFirst = new(@"\b(send|delete|remove|erase|discard|don'?t save|post|publish|share|submit|confirm|accept|agree|allow|install|uninstall|update|restart|shut ?down|sign ?out|log ?out|reset|format|unsubscribe|block|report|leave|end call|hang up|call|forward|reply all|empty|clear (all )?(history|data|browsing|cache|chat|conversation|messages|cookies|everything))\b",   // a bare "Clear" (Calculator) only clears the input
        RegexOptions.IgnoreCase);
    /// <summary>Money: never pressed, the user does it themselves.</summary>
    static readonly Regex Money = new(@"\b(pay|buy|purchase|checkout|check out|place (your )?order|order now|add to cart|transfer|donate|subscribe now|upgrade now|confirm payment)\b",
        RegexOptions.IgnoreCase);

    static readonly ControlType[] Pressable =
    [
        ControlType.Button, ControlType.MenuItem, ControlType.Hyperlink, ControlType.TabItem, ControlType.ListItem,
        ControlType.CheckBox, ControlType.RadioButton, ControlType.SplitButton, ControlType.TreeItem,
    ];
    static readonly ControlType[] Typable = [ControlType.Edit, ControlType.Document, ControlType.ComboBox];

    // ------------------------------------------------------------------ finding the window and its parts

    /// <summary>The named app's window, or the one in front (never Bolt's own).</summary>
    static async Task<AppWindow?> Target(ToolCall c, ToolContext ctx)
    {
        // an app opened a moment ago ("open calculator and press 7") may take a few seconds to show its window
        for (int i = 0; ; i++)
        {
            var w = await ctx.Ui.InvokeAsync(() => c.Arg("app") is { Length: > 0 } a ? WindowTools.Find(a) : WindowTools.Windows().FirstOrDefault());
            if (w is not null || c.Arg("app").Length == 0 || i >= 8) return w;
            await Task.Delay(500);
        }
    }

    static ToolResult NoWindow(ToolCall c) => c.Arg("app") is { Length: > 0 } a
        ? ToolResult.Fail($"{a} isn't open", "Open it first, then ask again")
        : ToolResult.Fail("No app window is open");

    /// <summary>UI Automation calls can hang on a busy app: give up after a few seconds.</summary>
    static async Task<T?> Within<T>(Func<T> work, double seconds = 6) where T : class
    {
        var t = Task.Run(work);
        return await Task.WhenAny(t, Task.Delay(TimeSpan.FromSeconds(seconds))) == t ? await t : null;
    }

    static string Clean(string s)
    {
        string t = Regex.Replace(s.Replace("&", ""), @"[^\p{L}\p{N}+\-*/=%. ]", " ").Trim().ToLowerInvariant();
        return Regex.Replace(t, @"\s+", " ");
    }

    /// <summary>What Calculator and similar apps call their keys: "7" is "Seven", "+" is "Plus".</summary>
    static readonly Dictionary<string, string> KeyWords = new()
    {
        ["0"] = "zero", ["1"] = "one", ["2"] = "two", ["3"] = "three", ["4"] = "four", ["5"] = "five", ["6"] = "six",
        ["7"] = "seven", ["8"] = "eight", ["9"] = "nine", ["+"] = "plus", ["-"] = "minus", ["*"] = "multiply by",
        ["x"] = "multiply by", ["×"] = "multiply by", ["times"] = "multiply by", ["÷"] = "divide by", ["/"] = "divide by", ["divided by"] = "divide by",
        ["="] = "equals", ["equal"] = "equals", ["."] = "decimal separator", ["point"] = "decimal separator",
    };

    /// <summary>Enabled, on-screen elements of these types in the window, with their names.</summary>
    static List<(AutomationElement El, string Name, ControlType Type)> Elements(IntPtr hwnd, ControlType[] types, int max = 400)
    {
        var list = new List<(AutomationElement, string, ControlType)>();
        try
        {
            var root = AutomationElement.FromHandle(hwnd);
            var cond = new AndCondition(
                new OrCondition(types.Select(t => (Condition)new PropertyCondition(AutomationElement.ControlTypeProperty, t)).Append(Condition.FalseCondition).ToArray()),
                new PropertyCondition(AutomationElement.IsEnabledProperty, true),
                new PropertyCondition(AutomationElement.IsOffscreenProperty, false));
            foreach (AutomationElement e in root.FindAll(TreeScope.Descendants, cond))
            {
                if (list.Count >= max) break;
                string name = "";
                try { name = e.Current.Name ?? ""; } catch (ElementNotAvailableException) { continue; }
                list.Add((e, name.Trim(), e.Current.ControlType));
            }
        }
        catch (Exception ex) { Log.Information("UI: couldn't read the window ({Err})", ex.GetType().Name); }
        return list;
    }

    /// <summary>The best name match: exact, then starts with, then all the words. Null if nothing, or several different names tie.</summary>
    static (AutomationElement El, string Name)? Best(List<(AutomationElement El, string Name, ControlType Type)> items, string spoken, out string[] ties)
    {
        ties = [];
        string want = Clean(Regex.Replace(spoken, @"\s+(button|tab|link|menu|option|item|checkbox|key)$", "", RegexOptions.IgnoreCase));
        if (want.Length == 0) return null;
        int Score(string name)
        {
            string n = Clean(name);
            if (n.Length == 0) return 0;
            if (n == want) return 4;
            if (n.StartsWith(want + " ") || n.StartsWith(want)) return 3;
            var words = want.Split(' ');
            if (words.All(w => Regex.IsMatch(n, $@"\b{Regex.Escape(w)}\b"))) return 2;
            return 0;
        }
        var scored = items.Select(i => (i.El, i.Name, S: Score(i.Name))).Where(x => x.S > 0).OrderByDescending(x => x.S).ToList();
        if (scored.Count == 0 && KeyWords.TryGetValue(want, out var alias)) return Best(items, alias, out ties);
        if (scored.Count == 0) return null;
        var top = scored.Where(x => x.S == scored[0].S).ToList();
        var names = top.Select(x => x.Name).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        if (names.Length > 1 && scored[0].S < 4) { ties = names.Take(5).ToArray(); return null; }
        return (top[0].El, top[0].Name);
    }

    /// <summary>
    /// Where the element with this name is on screen (its centre), if the app shares its buttons. The vision click uses
    /// it to land on the real button the picture showed, since the model's coordinates are only roughly right.
    /// </summary>
    internal static async Task<(int X, int Y, string Name)?> Locate(IntPtr hwnd, string name)
    {
        if (name.Trim().Length == 0) return null;
        return await Within(() =>
        {
            var hit = Best(Elements(hwnd, [.. Pressable, .. Typable]), name, out _);
            if (hit is not { } h) return null;
            var r = h.El.Current.BoundingRectangle;
            return r.IsEmpty ? null : new Tuple<int, int, string>((int)(r.X + r.Width / 2), (int)(r.Y + r.Height / 2), h.Name);
        }, 3) is { } t ? (t.Item1, t.Item2, t.Item3) : null;
    }

    static string AppName(AppWindow w) => w.App.Length > 0 ? w.App : w.Title;

    // ------------------------------------------------------------------ list

    sealed class ListControls : ITool
    {
        public string Name => "list_controls";
        public string Description => "List the buttons, text fields and text visible in an app's window: what can be pressed or typed into, and what it shows (e.g. Calculator's result).";
        public IReadOnlyList<ToolParam> Params => [AppParam];
        public Risk RiskOf(ToolCall c) => Risk.Safe;

        public async Task<ToolResult> RunAsync(ToolCall c, ToolContext ctx)
        {
            if (await Target(c, ctx) is not { } w) return NoWindow(c);
            var read = await Within(() =>
            {
                var all = Elements(w.Hwnd, [.. Pressable, .. Typable, ControlType.Text], 260);
                return new Tuple<List<(AutomationElement El, string Name, ControlType Type)>, List<string>>(all, Chosen(all));
            });
            var items = read?.Item1;
            if (items is null) return ToolResult.Fail($"{AppName(w)} didn't answer", "It may be busy");
            var buttons = items.Where(i => !Typable.Contains(i.Type) && i.Name.Length > 0).Select(i => i.Name).Distinct().Take(40).ToList();
            var fields = items.Where(i => Typable.Contains(i.Type)).Select(i => i.Name.Length > 0 ? i.Name : "(unnamed field)").Distinct().Take(10).ToList();
            // what the window shows ("Display is 36" in Calculator), so the AI reports results it can see
            var texts = items.Where(i => i.Type == ControlType.Text && i.Name.Length is > 0 and < 120).Select(i => i.Name).Distinct().Take(15).ToList();
            if (buttons.Count == 0 && fields.Count == 0) return ToolResult.Fail($"I can't see inside {AppName(w)}", "This app doesn't share its buttons with Windows");
            return new ToolResult(true, $"{buttons.Count} buttons, {fields.Count} fields in {AppName(w)}",
                $"Buttons: {string.Join(" · ", buttons)}" + (fields.Count > 0 ? $"  Fields: {string.Join(" · ", fields)}" : "")
                + (read!.Item2.Count > 0 ? $"  Chosen now: {string.Join(" · ", read.Item2)}" : "")
                + (texts.Count > 0 ? $"  Shows: {string.Join(" · ", texts)}" : ""));
        }

        /// <summary>What's picked in drop-downs and ticked in check boxes. Never what's typed in a text box: that is the user's own.</summary>
        static List<string> Chosen(List<(AutomationElement El, string Name, ControlType Type)> all)
        {
            var list = new List<string>();
            foreach (var (el, name, type) in all)
            {
                if (list.Count >= 12) break;
                try
                {
                    string label = name.TrimEnd(':', ' ');
                    if (type == ControlType.ComboBox && el.TryGetCurrentPattern(ValuePattern.Pattern, out var v)
                        && ((ValuePattern)v).Current is { IsReadOnly: true, Value: { Length: > 0 and < 80 } value })
                        list.Add($"{(label.Length > 0 ? label : "(unnamed list)")} = {value}");
                    else if (type == ControlType.CheckBox && label.Length > 0 && el.TryGetCurrentPattern(TogglePattern.Pattern, out var t))
                        list.Add($"{label} = {(((TogglePattern)t).Current.ToggleState == ToggleState.On ? "on" : "off")}");
                }
                catch (Exception ex) when (ex is ElementNotAvailableException or InvalidOperationException or System.Runtime.InteropServices.COMException) { }
            }
            return list;
        }
    }

    // ------------------------------------------------------------------ press a button

    sealed class PressButton : ITool
    {
        public string Name => "press_button";
        public string Description => "Press a button, menu item, tab or link in an app by its name (\"press 7 in Calculator\", \"click Save\"). Several buttons in a row: give all their names in one call, separated by commas (\"1, 2, multiply by, 3, equals\"). Buttons that send, delete or confirm make Bolt ask first; payment buttons are never pressed.";
        public IReadOnlyList<ToolParam> Params => [new("name", "The button's name as the user said it; several separated by commas to press them in order", Required: true), AppParam];
        public Risk RiskOf(ToolCall c) => Risk.Change;

        public async Task<ToolResult> RunAsync(ToolCall c, ToolContext ctx)
        {
            if (await Target(c, ctx) is not { } w) return NoWindow(c);
            string app = AppName(w);
            if (Money.IsMatch(c.Arg("name"))) return ToolResult.Fail("I won't press payment buttons", "Please do that one yourself");
            var names = c.Arg("name").Contains(',')
                ? c.Arg("name").Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries).Take(30).ToList()
                : [c.Arg("name")];
            return await ScreenGlow.During(ctx.Ui, w.Hwnd, () => PressAll(w, app, names, ctx));
        }

        static async Task<ToolResult> PressAll(AppWindow w, string app, List<string> names, ToolContext ctx)
        {
            var pressed = new List<string>();
            foreach (var n in names)
            {
                var r = await PressOne(w, app, n, ctx);
                if (!r.Ok)
                    return pressed.Count == 0 ? r : ToolResult.Fail($"Pressed {string.Join(", ", pressed)}, then: {r.Title}", r.Detail);
                pressed.Add(r.Title["Pressed ".Length..]);
                if (names.Count > 1) await Task.Delay(60);
            }
            // what the app shows now (Calculator's "Display is 36"), so the answer comes from the screen
            var shown = names.Count > 1 ? await Within(() => Elements(w.Hwnd, [ControlType.Text, ControlType.Button], 300)) : null;
            string display = shown?.Select(i => i.Name).FirstOrDefault(n => Regex.IsMatch(n, @"^(display|result)\b", RegexOptions.IgnoreCase)) ?? "";
            return new ToolResult(true, $"Pressed {string.Join(", ", pressed)}", display.Length > 0 ? $"{app} · {display}" : app);
        }

        static async Task<ToolResult> PressOne(AppWindow w, string app, string spoken, ToolContext ctx)
        {
            var items = await Within(() => Elements(w.Hwnd, Pressable));
            if (items is null) return ToolResult.Fail($"{app} didn't answer", "It may be busy");
            var hit = Best(items, spoken, out var ties);
            if (hit is null)
                return ties.Length > 0
                    ? ToolResult.Fail($"Which one? {string.Join(", ", ties)}", $"Several buttons in {app} match")
                    : ToolResult.Fail($"No “{spoken}” button in {app}", items.Count == 0 ? "This app doesn't share its buttons with Windows" : "list_controls shows what's there");
            var (el, name) = hit.Value;
            if (Money.IsMatch(name)) return ToolResult.Fail("I won't press payment buttons", "Please do that one yourself");
            if (AskFirst.IsMatch(name))
            {
                if (ctx.Confirm is null) return ToolResult.Fail("That needs your OK", $"“{name}” in {app}");
                Log.Information("Tool press_button: asking about “{Name}” in {App}", name, app);
                if (!await ctx.Confirm($"Press “{name}” in {app}?", "It may send, delete or confirm something")) return ToolRegistry.Declined;
            }
            await ctx.Ui.InvokeAsync(() => WindowFront.Activate(w.Hwnd));
            string? how = await Within(() => Press(el));
            return how is null || how == "none"
                ? ToolResult.Fail($"Couldn't press “{name}”", how is null ? $"{app} didn't answer" : "Windows doesn't let this button be pressed")
                : new ToolResult(true, $"Pressed {name}", app);
        }

        static string Press(AutomationElement e)
        {
            try
            {
                if (e.TryGetCurrentPattern(InvokePattern.Pattern, out var p)) { ((InvokePattern)p).Invoke(); return "invoke"; }
                if (e.TryGetCurrentPattern(TogglePattern.Pattern, out p)) { ((TogglePattern)p).Toggle(); return "toggle"; }
                if (e.TryGetCurrentPattern(SelectionItemPattern.Pattern, out p)) { ((SelectionItemPattern)p).Select(); return "select"; }
                if (e.TryGetCurrentPattern(ExpandCollapsePattern.Pattern, out p)) { ((ExpandCollapsePattern)p).Expand(); return "expand"; }
            }
            catch (Exception ex) { Log.Information("UI: press failed ({Err})", ex.GetType().Name); }
            return "none";
        }
    }

    // ------------------------------------------------------------------ type

    sealed class TypeText : ITool
    {
        public string Name => "type_text";
        public string Description => "Type text into an app (the field that has the focus, or a field named by the user). Never presses Enter, so nothing is sent; never types into password fields.";
        public IReadOnlyList<ToolParam> Params =>
        [
            new("text", "Exactly what to type", Required: true),
            AppParam,
            new("field", "The field's name if the user named one, e.g. \"search\", \"subject\"; empty for the one with the focus"),
        ];
        public Risk RiskOf(ToolCall c) => Risk.Change;

        public async Task<ToolResult> RunAsync(ToolCall c, ToolContext ctx)
        {
            string text = Regex.Replace(c.Arg("text"), @"\r?\n", " ");
            if (text.Length == 0) return ToolResult.Fail("What should I type?");
            if (text.Length > 2000) return ToolResult.Fail("That's too long to type", "2000 characters at most");
            // Bolt never types passwords, PINs or card numbers, even dictated ones (same list as memory)
            if (Core.Memory.Secret.IsMatch(text)) return ToolResult.Fail("I won't type passwords, PINs or card numbers", "Please type that one yourself");
            if (await Target(c, ctx) is not { } w) return NoWindow(c);
            string app = AppName(w);

            // find the field first (no focus change yet), so a password box is refused before anything happens
            var field = await Within(() => FindField(w.Hwnd, c.Arg("field")));
            if (field is null) return ToolResult.Fail($"{app} didn't answer", "It may be busy");
            if (field.Problem is { } why) return ToolResult.Fail(why, app);

            return await ScreenGlow.During(ctx.Ui, w.Hwnd, () => TypeInto(w, app, field.El, text, ctx));
        }

        static async Task<ToolResult> TypeInto(AppWindow w, string app, AutomationElement? el0, string text, ToolContext ctx)
        {
            bool front = await ctx.Ui.InvokeAsync(() => WindowFront.Activate(w.Hwnd));
            if (!front) return ToolResult.Fail($"Windows didn't let me switch to {app}", "Nothing was typed");
            if (el0 is { } el) await Within(() => { try { el.SetFocus(); } catch { } return ""; }, 2);
            await Task.Delay(120);
            // the keys go to whatever is in front: check it's still the right app
            if (!await ctx.Ui.InvokeAsync(() => IsFrontApp(w.Hwnd))) return ToolResult.Fail($"{app} isn't in front any more", "Nothing was typed");
            if (!Keyboard.Type(text)) return ToolResult.Fail("Windows blocked typing", "An app running as admin may be in front");
            return new ToolResult(true, $"Typed in {app}", Clip(text) + "  · not sent");
        }

        sealed record Field(AutomationElement? El, string? Problem);

        static Field FindField(IntPtr hwnd, string spoken)
        {
            try
            {
                if (spoken.Length > 0)
                {
                    var items = Elements(hwnd, Typable);
                    var hit = Best(items, spoken, out _);
                    if (hit is null) return new(null, $"No “{spoken}” field");
                    return Check(hit.Value.El);
                }
                // the focused element, if it's inside this window and takes text
                var f = AutomationElement.FocusedElement;
                if (f is not null && Inside(f, hwnd) && TakesText(f)) return Check(f);
                var first = Elements(hwnd, Typable, 20).FirstOrDefault(i => TakesText(i.El));
                return first.El is null ? new(null, null) : Check(first.El);   // none found: type where the app's focus lands
            }
            catch (Exception ex) { Log.Information("UI: field lookup failed ({Err})", ex.GetType().Name); return new(null, null); }
        }

        static Field Check(AutomationElement e) =>
            e.Current.IsPassword ? new(null, "I won't type into password fields") : new(e, null);

        static bool TakesText(AutomationElement e) =>
            e.Current.ControlType == ControlType.Edit || e.Current.ControlType == ControlType.Document ||
            e.TryGetCurrentPattern(ValuePattern.Pattern, out _);

        static bool Inside(AutomationElement e, IntPtr hwnd)
        {
            var walker = TreeWalker.ControlViewWalker;
            for (var x = e; x is not null; x = walker.GetParent(x))
                if (x.Current.NativeWindowHandle == hwnd.ToInt32()) return true;
            return false;
        }
    }

    // ------------------------------------------------------------------ keys

    sealed class PressKeys : ITool
    {
        public string Name => "press_keys";
        public string Description => "Press a key or shortcut in an app: \"ctrl+s\" (save), \"ctrl+z\", \"enter\", \"escape\", \"tab\", \"f5\", arrows. Enter and Delete make Bolt ask first. Not for closing apps (use close_app) or locking (lock_pc).";
        public IReadOnlyList<ToolParam> Params => [new("keys", "Keys joined with +, e.g. \"ctrl+s\", \"enter\", \"alt+left\"", Required: true), AppParam];
        public Risk RiskOf(ToolCall c) => Risk.Change;

        static readonly Dictionary<string, ushort> Named = new(StringComparer.OrdinalIgnoreCase)
        {
            ["ctrl"] = 0x11, ["control"] = 0x11, ["shift"] = 0x10, ["alt"] = 0x12, ["win"] = 0x5B, ["windows"] = 0x5B,
            ["enter"] = 0x0D, ["return"] = 0x0D, ["escape"] = 0x1B, ["esc"] = 0x1B, ["tab"] = 0x09, ["space"] = 0x20,
            ["backspace"] = 0x08, ["delete"] = 0x2E, ["del"] = 0x2E, ["home"] = 0x24, ["end"] = 0x23,
            ["plus"] = 0xBB, ["minus"] = 0xBD,
            ["pageup"] = 0x21, ["page up"] = 0x21, ["pagedown"] = 0x22, ["page down"] = 0x22,
            ["left"] = 0x25, ["up"] = 0x26, ["right"] = 0x27, ["down"] = 0x28,
        };

        public async Task<ToolResult> RunAsync(ToolCall c, ToolContext ctx)
        {
            string said = c.Arg("keys").ToLowerInvariant().Replace("control", "ctrl").Trim();
            var keys = new List<ushort>();
            foreach (var part in Regex.Split(said, @"\s*\+\s*|\s+(?=\S)").Where(p => p.Length > 0))
            {
                if (Named.TryGetValue(part, out var vk)) keys.Add(vk);
                else if (Regex.IsMatch(part, "^f([1-9]|1[0-2])$")) keys.Add((ushort)(0x70 + int.Parse(part[1..]) - 1));
                else if (Regex.IsMatch(part, "^[a-z0-9]$")) keys.Add(char.ToUpperInvariant(part[0]));
                else return ToolResult.Fail($"I don't know the key “{part}”");
            }
            if (keys.Count == 0 || keys.Count > 4) return ToolResult.Fail("Which keys?");
            bool ctrl = keys.Contains(0x11), alt = keys.Contains(0x12), win = keys.Contains(0x5B);
            if ((alt && keys.Contains(0x73)) || (ctrl && alt && keys.Contains(0x2E)) || (win && keys.Contains('L')))
                return ToolResult.Fail("I won't press that shortcut", "Say \"close …\" or \"lock the PC\" instead");
            if (await Target(c, ctx) is not { } w) return NoWindow(c);
            string app = AppName(w);
            if (keys.Contains(0x0D) || keys.Contains(0x2E))
            {
                if (ctx.Confirm is null) return ToolResult.Fail("That needs your OK", $"{said} in {app}");
                if (!await ctx.Confirm($"Press {Pretty(said)} in {app}?", keys.Contains(0x0D) ? "It may send or submit something" : "It may delete something")) return ToolRegistry.Declined;
            }
            return await ScreenGlow.During(ctx.Ui, w.Hwnd, async () =>
            {
                if (!await ctx.Ui.InvokeAsync(() => WindowFront.Activate(w.Hwnd))) return ToolResult.Fail($"Windows didn't let me switch to {app}", "No keys were pressed");
                await Task.Delay(80);
                if (!await ctx.Ui.InvokeAsync(() => IsFrontApp(w.Hwnd))) return ToolResult.Fail($"{app} isn't in front any more", "No keys were pressed");
                Keyboard.Press([.. keys]);
                return new ToolResult(true, $"Pressed {Pretty(said)}", app);
            });
        }

        static string Pretty(string s) => string.Join("+", Regex.Split(s, @"\s*\+\s*|\s+").Where(p => p.Length > 0)
            .Select(p => p.Length <= 3 ? p.ToUpperInvariant() : char.ToUpperInvariant(p[0]) + p[1..]));
    }

    // ------------------------------------------------------------------ helpers

    static bool IsFrontApp(IntPtr hwnd)
    {
        IntPtr fg = GetForegroundWindow();
        if (fg == hwnd) return true;
        GetWindowThreadProcessId(fg, out uint a);
        GetWindowThreadProcessId(hwnd, out uint b);
        return a != 0 && a == b;   // a dialog of the same app is fine
    }

    static string Clip(string s) => s.Length <= 50 ? s : s[..47] + "…";

    [DllImport("user32")] static extern IntPtr GetForegroundWindow();
    [DllImport("user32")] static extern uint GetWindowThreadProcessId(IntPtr h, out uint pid);
}
