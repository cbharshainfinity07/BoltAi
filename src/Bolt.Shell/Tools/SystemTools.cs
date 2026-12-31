using System.Diagnostics;
using System.Management;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using Microsoft.Win32;
using Serilog;
using Windows.Devices.Radios;

namespace Bolt.Shell.Tools;

/// <summary>
/// M4: Windows settings by voice. Wi-Fi and Bluetooth on/off, screen brightness, dark mode, and opening a page of the
/// Settings app. Every change can be undone ("undo" puts the old value back). Only built-in Windows APIs: nothing runs
/// in the background, nothing to install.
/// </summary>
public static class SystemTools
{
    public static IEnumerable<ITool> All() => [new SetRadio(), new SetBrightness(), new SetTheme(), new OpenSettings()];

    // ------------------------------------------------------------------ Wi-Fi and Bluetooth

    sealed class SetRadio : ITool
    {
        public string Name => "set_radio";
        public string Description => "Turn Wi-Fi or Bluetooth on or off. Turning Wi-Fi off also cuts the internet (and Bolt's AI) until it's back on.";
        public IReadOnlyList<ToolParam> Params =>
        [
            new("radio", "Which one", Required: true, Choices: ["wifi", "bluetooth"]),
            new("state", "On or off", Required: true, Choices: ["on", "off"]),
        ];
        public Risk RiskOf(ToolCall c) => Risk.Change;

        public async Task<ToolResult> RunAsync(ToolCall c, ToolContext ctx)
        {
            bool wifi = Regex.IsMatch(c.Arg("radio"), "wi-?fi|wlan|wireless|internet", RegexOptions.IgnoreCase);
            bool on = c.Arg("state").Equals("on", StringComparison.OrdinalIgnoreCase);
            string label = wifi ? "Wi-Fi" : "Bluetooth";
            // typed dev tests never really cut the Wi-Fi: it would cut the AI (and the test) off mid-run
            if (wifi && !on && ChangeTools.DryRunPower)
            {
                Log.Warning("Tool set_radio: DEV dry run — Wi-Fi off not done");
                return ChangeTools.Pretended("Wi-Fi off");
            }
            return await Set(wifi ? RadioKind.WiFi : RadioKind.Bluetooth, label, on, remember: true);
        }

        internal static async Task<ToolResult> Set(RadioKind kind, string label, bool on, bool remember)
        {
            try
            {
                if (await Radio.RequestAccessAsync() != RadioAccessStatus.Allowed)
                    return ToolResult.Fail($"Windows didn't let me switch {label}", "Settings › Privacy › Radios: allow apps to control radios");
                var radios = (await Radio.GetRadiosAsync()).Where(r => r.Kind == kind).ToList();
                if (radios.Count == 0) return ToolResult.Fail($"This PC has no {label}");
                var want = on ? RadioState.On : RadioState.Off;
                var was = radios[0].State;
                if (was == want) return new ToolResult(true, $"{label} is already {(on ? "on" : "off")}");
                if (was == RadioState.Disabled)
                    return ToolResult.Fail($"{label} is turned off in Windows", "Airplane mode or a hardware switch may be on");
                foreach (var r in radios)
                {
                    var res = await r.SetStateAsync(want);
                    if (res != RadioAccessStatus.Allowed) return ToolResult.Fail($"Windows didn't let me switch {label}", res.ToString());
                }
                if (remember)
                    UndoStack.Push($"{label} {(on ? "on" : "off")}", () => Set(kind, label, !on, remember: false));
                return new ToolResult(true, $"{label} {(on ? "on" : "off")}", remember ? "Say \"undo\" to switch it back" : "");
            }
            catch (Exception ex)
            {
                Log.Warning(ex, "Tool set_radio failed");
                return ToolResult.Fail($"Couldn't switch {label}", ex.GetType().Name);
            }
        }
    }

    // ------------------------------------------------------------------ brightness

    internal sealed class SetBrightness : ITool
    {
        public string Name => "set_brightness";
        public string Description => "Set the laptop screen's brightness: a level 0–100, or \"up\" / \"down\" by a step. External monitors usually can't be changed.";
        public IReadOnlyList<ToolParam> Params =>
        [
            new("level", "0 to 100, if the user said a number"),
            new("change", "\"up\" or \"down\" if the user said brighter / dimmer", Choices: ["up", "down"]),
        ];
        public Risk RiskOf(ToolCall c) => Risk.Change;

        public async Task<ToolResult> RunAsync(ToolCall c, ToolContext ctx)
        {
            var now = await Task.Run(Current);
            if (now is null) return ToolResult.Fail("I can't change this screen's brightness", "Windows only controls built-in laptop screens");
            int target;
            if (int.TryParse(Regex.Replace(c.Arg("level"), @"[^\d]", ""), out int lvl)) target = lvl;
            else if (c.Arg("change") is "up" or "down") target = now.Value + (c.Arg("change") == "up" ? 20 : -20);
            else return ToolResult.Fail("How bright?", "Say a number, or brighter / dimmer");
            target = Math.Clamp(target, 0, 100);
            if (target == now) return new ToolResult(true, $"Brightness is already {target}%");
            return await Apply(now.Value, target, remember: true);
        }

        static async Task<ToolResult> Apply(int from, int to, bool remember)
        {
            bool ok = await Task.Run(() => Write(to));
            if (!ok) return ToolResult.Fail("Couldn't change the brightness");
            if (remember) UndoStack.Push($"brightness {from}% → {to}%", () => Apply(to, from, remember: false));
            return new ToolResult(true, $"Brightness {to}%", remember ? $"Was {from}%" : "");
        }

        internal static int? Current()
        {
            try
            {
                using var s = new ManagementObjectSearcher(@"root\WMI", "SELECT CurrentBrightness FROM WmiMonitorBrightness");
                foreach (ManagementObject o in s.Get()) using (o) return Convert.ToInt32(o["CurrentBrightness"]);
            }
            catch (Exception ex) { Log.Information("Brightness: not available ({Err})", ex.GetType().Name); }
            return null;
        }

        internal static bool Write(int level)
        {
            try
            {
                using var s = new ManagementObjectSearcher(@"root\WMI", "SELECT * FROM WmiMonitorBrightnessMethods");
                bool any = false;
                foreach (ManagementObject o in s.Get())
                    using (o) { o.InvokeMethod("WmiSetBrightness", [(uint)1, (byte)level]); any = true; }
                return any;
            }
            catch (Exception ex) { Log.Warning(ex, "Brightness: set failed"); return false; }
        }
    }

    // ------------------------------------------------------------------ dark mode

    sealed class SetTheme : ITool
    {
        const string Key = @"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize";

        public string Name => "set_theme";
        public string Description => "Switch Windows (apps and taskbar) to dark mode or light mode.";
        public IReadOnlyList<ToolParam> Params => [new("mode", "Dark or light", Required: true, Choices: ["dark", "light"])];
        public Risk RiskOf(ToolCall c) => Risk.Change;

        public Task<ToolResult> RunAsync(ToolCall c, ToolContext ctx)
        {
            bool dark = c.Arg("mode").Equals("dark", StringComparison.OrdinalIgnoreCase);
            var (apps, system) = Read();
            int want = dark ? 0 : 1;
            if (apps == want && system == want) return Task.FromResult(new ToolResult(true, $"Already in {(dark ? "dark" : "light")} mode"));
            if (!Write(want, want)) return Task.FromResult(ToolResult.Fail("Couldn't change the theme"));
            UndoStack.Push($"{(dark ? "dark" : "light")} mode", () =>
                Task.FromResult(Write(apps, system) ? new ToolResult(true, "Theme is back") : ToolResult.Fail("Couldn't put the theme back")));
            return Task.FromResult(new ToolResult(true, dark ? "Dark mode on" : "Light mode on"));
        }

        static (int Apps, int System) Read()
        {
            using var k = Registry.CurrentUser.OpenSubKey(Key);
            return (k?.GetValue("AppsUseLightTheme") as int? ?? 1, k?.GetValue("SystemUsesLightTheme") as int? ?? 1);
        }

        static bool Write(int apps, int system)
        {
            try
            {
                using var k = Registry.CurrentUser.CreateSubKey(Key);
                k.SetValue("AppsUseLightTheme", apps, RegistryValueKind.DWord);
                k.SetValue("SystemUsesLightTheme", system, RegistryValueKind.DWord);
                // what the Settings app does after changing it: open apps and the taskbar repaint
                SendMessageTimeout(new IntPtr(0xFFFF), 0x001A, IntPtr.Zero, "ImmersiveColorSet", 0x0002, 200, out _);
                return true;
            }
            catch (Exception ex) { Log.Warning(ex, "Theme: set failed"); return false; }
        }
    }

    // ------------------------------------------------------------------ Settings pages

    /// <summary>Spoken page name → ms-settings page. Longer names first where one contains another.</summary>
    static readonly (string Words, string Page, string Label)[] Pages =
    [
        (@"night ?light|blue light", "nightlight", "Night light"),
        (@"text size|font size", "easeofaccess-display", "Text size"),
        (@"magnifier", "easeofaccess-magnifier", "Magnifier"),
        (@"colou?r filters?|colou?r ?blind", "easeofaccess-colorfilter", "Color filters"),
        (@"live captions?|captions?|subtitles", "easeofaccess-closedcaptioning", "Captions"),
        (@"display|screen|resolution|brightness|scale|scaling", "display", "Display"),
        (@"bluetooth|devices?|headphones?|earbuds|mouse pair", "bluetooth", "Bluetooth & devices"),
        (@"wi-?fi|wireless|wlan", "network-wifi", "Wi-Fi"),
        (@"air ?plane|aeroplane|flight mode", "network-airplanemode", "Airplane mode"),
        (@"hotspot", "network-mobilehotspot", "Mobile hotspot"),
        (@"vpn", "network-vpn", "VPN"),
        (@"network|internet|ethernet", "network", "Network & internet"),
        (@"sound|audio|volume|speakers?|microphone|mic", "sound", "Sound"),
        (@"notifications?", "notifications", "Notifications"),
        (@"focus|do not disturb", "quiethours", "Focus"),
        (@"battery|power|sleep", "powersleep", "Power & battery"),
        (@"storage|disk|space", "storagesense", "Storage"),
        (@"default apps?", "defaultapps", "Default apps"),
        (@"startup( apps)?", "startupapps", "Startup apps"),
        (@"apps?|programs?|installed", "appsfeatures", "Installed apps"),
        (@"wallpaper|background", "personalization-background", "Background"),
        (@"colou?rs?|dark mode|light mode|theme", "colors", "Colors"),
        (@"lock ?screen", "lockscreen", "Lock screen"),
        (@"taskbar", "taskbar", "Taskbar"),
        (@"personali[sz]ation", "personalization", "Personalization"),
        (@"keyboard|typing", "typing", "Typing"),
        (@"touchpad|trackpad", "devices-touchpad", "Touchpad"),
        (@"mouse|pointer speed", "mousetouchpad", "Mouse"),
        (@"printers?|scanners?", "printers", "Printers"),
        (@"date|time|time ?zone|clock", "dateandtime", "Date & time"),
        (@"language|region", "regionlanguage", "Language & region"),
        (@"accounts?|sign.?in|password|pin", "signinoptions", "Sign-in options"),
        (@"privacy|permissions?|camera|location", "privacy", "Privacy & security"),
        (@"windows update|updates?", "windowsupdate", "Windows Update"),
        (@"about|system info|pc info|specs", "about", "About"),
        (@"accessibility|narrator|magnifier", "easeofaccess", "Accessibility"),
        (@"gaming|game mode", "gaming-gamemode", "Game mode"),
        (@"system", "", "Settings"),
    ];

    sealed class OpenSettings : ITool
    {
        public string Name => "open_settings";
        public string Description => "Open the Windows Settings app, on a page if one is named (display, bluetooth, wifi, sound, battery, storage, apps, notifications, night light, updates, privacy…).";
        public IReadOnlyList<ToolParam> Params => [new("page", "The page the user named, in their words; empty for the main page")];
        public Risk RiskOf(ToolCall c) => Risk.Safe;

        public Task<ToolResult> RunAsync(ToolCall c, ToolContext ctx)
        {
            string said = c.Arg("page").ToLowerInvariant().Replace("settings", "").Trim();
            (string Words, string Page, string Label) page = said.Length == 0 ? ("", "", "Settings")
                : Pages.FirstOrDefault(p => Regex.IsMatch(said, $@"\b({p.Words})\b"));
            if (page.Label is null) return Task.FromResult(ToolResult.Fail($"I don't know a “{said}” page", "Opening Settings needs a page like display, sound or bluetooth"));
            try
            {
                Process.Start(new ProcessStartInfo("ms-settings:" + page.Page) { UseShellExecute = true })?.Dispose();
                return Task.FromResult(new ToolResult(true, page.Page.Length == 0 ? "Opened Settings" : $"Opened {page.Label} settings"));
            }
            catch (Exception ex) { return Task.FromResult(ToolResult.Fail("Couldn't open Settings", ex.GetType().Name)); }
        }
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    static extern IntPtr SendMessageTimeout(IntPtr hWnd, uint msg, IntPtr wParam, string lParam, uint flags, uint timeout, out IntPtr result);
}
