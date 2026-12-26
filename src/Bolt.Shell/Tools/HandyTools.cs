using System.IO;
using System.Runtime.InteropServices;
using Bolt.Shell.Core;
using Bolt.Shell.Sense;
using Serilog;

namespace Bolt.Shell.Tools;

/// <summary>Small everyday jobs around the PC: maps, reading notes and the clipboard out, the Recycle Bin, USB sticks.</summary>
public static class HandyTools
{
    public static IEnumerable<ITool> All() => [new Maps(), new ReadNotes(), new ReadClipboard(), new EmptyBin(), new Eject(), new WriteMessage(), new AddEvent(), new CallNumber(), new SaveContact()];

    /// <summary>"Directions to Hubli", "restaurants near me": Google Maps in the user's browser. Bolt itself sends nothing.</summary>
    sealed class Maps : ITool
    {
        public string Name => "open_map";
        public string Description => "Opens Google Maps in the browser: the way to a place, or places of a kind near the user (\"petrol pump\").";
        public IReadOnlyList<ToolParam> Params => [new("to", "Where to go; empty for a search"), new("from", "Starting point, only if the user said one"), new("find", "What to look for nearby")];
        public Risk RiskOf(ToolCall c) => Risk.Safe;

        public async Task<ToolResult> RunAsync(ToolCall c, ToolContext ctx)
        {
            string to = c.Arg("to"), from = c.Arg("from"), find = c.Arg("find"), city = Memory.City();
            if (to.Length == 0 && find.Length == 0) return ToolResult.Fail("Where to?", "Say: directions to the railway station");
            string url = to.Length > 0
                ? $"https://www.google.com/maps/dir/?api=1&destination={Uri.EscapeDataString(to)}{(from.Length > 0 ? "&origin=" + Uri.EscapeDataString(from) : "")}"
                : $"https://www.google.com/maps/search/?api=1&query={Uri.EscapeDataString(find + (city.Length > 0 ? $" near {city}" : " near me"))}";
            if (await Browser.Open(url, ctx.Ui) is { } why) return ToolResult.Fail("I couldn't open the map", why);
            return new ToolResult(true, to.Length > 0 ? $"Here's the way to {to}" : $"Here's what I found for {find} near you", "Google Maps");
        }
    }

    /// <summary>Opens the message, written and ready. Bolt never presses Send: the user does, after a look at it.</summary>
    sealed class WriteMessage : ITool
    {
        public string Name => "write_message";
        public string Description => "Writes a WhatsApp message or an email and opens it ready to send; the user presses Send. The only way to message somebody: never type into a chat app instead.";
        public IReadOnlyList<ToolParam> Params => [new("via", "whatsapp (also for \"text\" or \"message\") or email", Choices: ["whatsapp", "email"]), new("to", "The person, in the user's words"), new("text", "The message, written as the user would send it"), new("about", "email: the subject, only if the user said one")];
        public Risk RiskOf(ToolCall c) => Risk.Safe;

        public async Task<ToolResult> RunAsync(ToolCall c, ToolContext ctx)
        {
            string to = c.Arg("to"), text = c.Arg("text"), about = c.Arg("about");
            if (text.Length == 0 && about.Length == 0) return ToolResult.Fail("What should it say?", "Say: text mom I'll be late");
            static string Q(string t) => Uri.EscapeDataString(t);
            string url, how;
            if (c.Arg("via") == "email")
            {
                string mail = Messages.MailOf(to) ?? "";
                url = $"mailto:{mail}?" + string.Join("&", new[] { about.Length > 0 ? "subject=" + Q(about) : "", text.Length > 0 ? "body=" + Q(text) : "" }.Where(x => x.Length > 0));
                how = mail.Length > 0 ? "check it and press Send" : $"add {Messages.Shown(to)}'s address and press Send";
            }
            else
            {
                string? number = Messages.NumberOf(to) is { } n ? Messages.International(n) : null;
                bool app = Installed("whatsapp");
                url = number is not null ? (app ? $"whatsapp://send/?phone={number}&text={Q(text)}" : $"https://wa.me/{number}?text={Q(text)}")
                    : app ? $"whatsapp://send/?text={Q(text)}" : $"https://wa.me/?text={Q(text)}";
                how = number is not null ? "check it and press Send" : $"pick {Messages.Shown(to)} and press Send";
            }
            if (await Launch(url, ctx) is { } why) return ToolResult.Fail("I couldn't open the message", why);
            return new ToolResult(true, $"Your {(c.Arg("via") == "email" ? "email" : "message")} is ready, {how}", text.Length > 90 ? text[..90] + "…" : text);
        }
    }

    /// <summary>Opens the calendar's page for a new event, filled in. The user presses Save.</summary>
    sealed class AddEvent : ITool
    {
        public string Name => "add_event";
        public string Description => "Opens a new calendar event filled in; the user presses Save. For meetings, appointments and birthdays the user wants on their calendar (not reminders).";
        public IReadOnlyList<ToolParam> Params => [new("title", "What it is", Required: true), new("date", "yyyy-MM-dd", Required: true), new("time", "HH:mm, 24-hour; empty for the whole day", Required: false), new("minutes", "How long, 60 if not said", Required: false)];
        public Risk RiskOf(ToolCall c) => Risk.Safe;

        public async Task<ToolResult> RunAsync(ToolCall c, ToolContext ctx)
        {
            string title = c.Arg("title").Trim();
            if (title.Length == 0) return ToolResult.Fail("What should the event be called?");
            if (Watches.Day(c.Arg("date")) is not { } day) return ToolResult.Fail("Which day is it on?", "Say: add a meeting tomorrow at 5");
            TimeSpan? time = TimeSpan.TryParse(c.Arg("time"), System.Globalization.CultureInfo.InvariantCulture, out var t) && t < TimeSpan.FromDays(1) ? t : null;
            int minutes = int.TryParse(c.Arg("minutes"), out int m) && m is >= 5 and <= 1440 ? m : 60;
            bool outlook = Sense.CalendarLink.Where == "Outlook";
            if (await Launch(NewEvent.Url(title, day, time, minutes, outlook), ctx) is { } why) return ToolResult.Fail("I couldn't open the calendar", why);
            string on = Watches.SayDay(c.Arg("date"), false, DateTime.Now).Trim(), at = time is null ? "" : $" at {DateTime.Today.Add(time.Value):h:mm tt}";
            return new ToolResult(true, $"{title}, {on}{at}, is ready in {(outlook ? "Outlook" : "Google Calendar")}, press Save", time is null ? "The whole day" : minutes == 60 ? "For an hour" : $"For {minutes} minutes");
        }
    }

    static bool Installed(string scheme)
    {
        try { using var k = Microsoft.Win32.Registry.ClassesRoot.OpenSubKey(scheme); return k?.GetValue("URL Protocol") is not null; }
        catch { return false; }
    }

    /// <summary>Opens a link of another app. Only the kind of link is logged, never the person or the words. Null when it worked.</summary>
    static async Task<string?> Launch(string url, ToolContext ctx)
    {
        string kind = url[..url.IndexOf(':')];
        if (ChangeTools.DryRunPower) { Log.Warning("DEV dry run: {Kind} link not opened ({Len} characters)", kind, url.Length); return null; }
        if (kind == "https") return await Browser.Open(url, ctx.Ui, personal: true);
        try
        {
            _ = WindowFront.ExpectWindow(kind, ctx.Ui);
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(url) { UseShellExecute = true })?.Dispose();
            Log.Information("Opened a {Kind} link", kind);
            return null;
        }
        catch (Exception ex) { Log.Warning("Couldn't open a {Kind} link: {Err}", kind, ex.GetType().Name); return kind == "tel" ? "Set up Phone Link on this PC first" : kind == "mailto" ? "No mail app is set up on this PC" : "The app didn't start"; }
    }

    /// <summary>Puts the number into Phone Link (or whatever makes calls here). The user presses Call.</summary>
    sealed class CallNumber : ITool
    {
        public string Name => "call_number";
        public string Description => "Opens the dialer with a number.";
        public bool ForAi => false;
        public IReadOnlyList<ToolParam> Params => [new("to", "Who"), new("emergency", "An emergency number was asked for")];
        public Risk RiskOf(ToolCall c) => Risk.Safe;

        public async Task<ToolResult> RunAsync(ToolCall c, ToolContext ctx)
        {
            string to = c.Arg("to");
            if (c.Arg("emergency").Length > 0) return ToolResult.Fail($"I can't make emergency calls. Call {Messages.Emergency()} from a phone now");
            if (Messages.NumberOf(to) is not { } number) return ToolResult.Fail($"I don't know {Messages.Shown(to)}'s number", $"Say: remember {(Messages.Shown(to) == to ? to : "my " + to)}'s number is, and then the number");
            if (await Launch("tel:" + number, ctx) is { } why) return ToolResult.Fail("I couldn't open the dialer", why);
            return new ToolResult(true, $"{(Messages.Phone(to) is null ? $"{char.ToUpperInvariant(Messages.Shown(to)[0])}{Messages.Shown(to)[1..]}'s number" : "The number")} is ready, press Call", Messages.Spaced(number));
        }
    }

    sealed class SaveContact : ITool
    {
        public string Name => "save_contact";
        public string Description => "Saves somebody's number or email address.";
        public bool ForAi => false;
        public IReadOnlyList<ToolParam> Params => [new("who", "Whose"), new("kind", "number or email"), new("value", "As it was said")];
        public Risk RiskOf(ToolCall c) => Risk.Safe;

        public Task<ToolResult> RunAsync(ToolCall c, ToolContext ctx)
        {
            string who = c.Arg("who"), kind = c.Arg("kind");
            if ((kind == "email" ? Messages.Mail(c.Arg("value")) : Messages.Phone(c.Arg("value"))) is not { } value)
                return Task.FromResult(ToolResult.Fail($"That doesn't sound like a whole {(kind == "email" ? "email address" : "phone number")}", "Say it once more, all of it"));
            var (ok, _, why) = Memory.Remember($"{who}'s {kind}", value);
            string shown = kind == "email" ? value : Messages.Spaced(value);
            return Task.FromResult(ok ? new ToolResult(true, $"Saved {who}'s {kind}: {shown}", "Only on this PC, never sent to the AI") : ToolResult.Fail("I couldn't save that", why));
        }
    }

    sealed class ReadNotes : ITool
    {
        public string Name => "read_notes";
        public string Description => "Reads the user's newest notes out.";
        public bool ForAi => false;
        public IReadOnlyList<ToolParam> Params => [];
        public Risk RiskOf(ToolCall c) => Risk.Safe;

        public Task<ToolResult> RunAsync(ToolCall c, ToolContext ctx) => ctx.Ui.InvokeAsync(() =>
        {
            var all = NotesStore.Latest?.Items.ToList() ?? [];
            if (all.Count == 0) return new ToolResult(true, "You have no notes", "Say: make a note, buy a charger");
            static string One(NoteItem n) => (n.Text.Length > 140 ? n.Text[..140].TrimEnd() + "…" : n.Text).ReplaceLineEndings(", ").TrimEnd('.', ' ');
            return all.Count == 1 ? new ToolResult(true, $"You have one note: {One(all[0])}")
                : new ToolResult(true, $"You have {all.Count} notes. The newest: {string.Join(". Then: ", all.Take(3).Select(One))}{(all.Count > 3 ? $". And {all.Count - 3} older ones" : "")}");
        }).Task;
    }

    sealed class ReadClipboard : ITool
    {
        public string Name => "read_clipboard";
        public string Description => "Reads out what was copied last.";
        public bool ForAi => false;
        public IReadOnlyList<ToolParam> Params => [];
        public Risk RiskOf(ToolCall c) => Risk.Safe;

        public Task<ToolResult> RunAsync(ToolCall c, ToolContext ctx) => ctx.Ui.InvokeAsync(() =>
        {
            try
            {
                if (System.Windows.Clipboard.ContainsText() && System.Windows.Clipboard.GetText().Trim() is { Length: > 0 } t)
                    return new ToolResult(true, $"You copied: {(t.Length > 300 ? t[..300].TrimEnd() + "…" : t).ReplaceLineEndings(" ")}");
                if (System.Windows.Clipboard.ContainsImage()) return new ToolResult(true, "You copied a picture");
                if (System.Windows.Clipboard.ContainsFileDropList())
                {
                    var files = System.Windows.Clipboard.GetFileDropList().Cast<string>().Select(Path.GetFileName).ToList();
                    return new ToolResult(true, files.Count == 1 ? $"You copied the file {files[0]}" : $"You copied {files.Count} files, the first is {files[0]}");
                }
                return new ToolResult(true, "Nothing is copied right now");
            }
            catch (COMException) { return ToolResult.Fail("Another app is using the clipboard", "Try again in a moment"); }
        }).Task;
    }

    /// <summary>Asks first, and says how much would go: what was in the bin can't be brought back.</summary>
    sealed class EmptyBin : IRiskyTool
    {
        public string Name => "empty_recycle_bin";
        public string Description => "Empties the Recycle Bin. Bolt asks the user first.";
        public bool ForAi => false;
        public IReadOnlyList<ToolParam> Params => [];
        public Risk RiskOf(ToolCall c) => Risk.Risky;
        public Task<ToolResult> RunAsync(ToolCall c, ToolContext ctx) => Task.FromResult(ToolResult.Fail("That needs your OK"));

        [StructLayout(LayoutKind.Sequential)] struct BinInfo { public uint Size; public long Bytes, Items; }
        [DllImport("shell32", CharSet = CharSet.Unicode)] static extern int SHQueryRecycleBin(string? root, ref BinInfo info);
        [DllImport("shell32", CharSet = CharSet.Unicode)] static extern int SHEmptyRecycleBin(IntPtr hwnd, string? root, uint flags);

        public Task<(ToolResult? Problem, Prepared? Plan)> PrepareAsync(ToolCall c, ToolContext ctx) => Task.Run<(ToolResult?, Prepared?)>(() =>
        {
            var info = new BinInfo { Size = (uint)Marshal.SizeOf<BinInfo>() };
            if (SHQueryRecycleBin(null, ref info) != 0) return (ToolResult.Fail("I can't look into the Recycle Bin"), null);
            if (info.Items == 0) return (new ToolResult(true, "The Recycle Bin is already empty"), null);
            string size = info.Bytes >= 1L << 30 ? $"{info.Bytes / (double)(1L << 30):0.#} GB" : $"{Math.Max(1, info.Bytes >> 20)} MB";
            string what = info.Items == 1 ? "One item" : $"{info.Items} items";
            return (null, new Prepared("Empty the Recycle Bin?", $"{what}, {size}. This can't be undone", () => Task.Run(() =>
            {
                if (ChangeTools.DryRunPower) { Log.Warning("DEV dry run: the Recycle Bin is not emptied"); return new ToolResult(true, "The Recycle Bin is empty", "Dev test: not really"); }
                const uint noConfirm = 1, noProgress = 2, noSound = 4;      // Bolt asked already
                int hr = SHEmptyRecycleBin(IntPtr.Zero, null, noConfirm | noProgress | noSound);
                return hr == 0 ? new ToolResult(true, "The Recycle Bin is empty", $"{size} free again") : ToolResult.Fail("Windows couldn't empty it", "A file in it may be in use");
            })));
        });
    }

    sealed class Eject : ITool
    {
        public string Name => "eject_usb";
        public string Description => "Safely removes a USB stick or memory card.";
        public bool ForAi => false;
        public IReadOnlyList<ToolParam> Params => [];
        public Risk RiskOf(ToolCall c) => Risk.Safe;

        static List<DriveInfo> Sticks() => [.. DriveInfo.GetDrives().Where(d => d.DriveType == DriveType.Removable && d.IsReady)];

        public async Task<ToolResult> RunAsync(ToolCall c, ToolContext ctx)
        {
            var sticks = await Task.Run(Sticks);
            if (sticks.Count == 0) return ToolResult.Fail("No USB stick is plugged in", "Big external disks: use the tray icon of Windows");
            if (sticks.Count > 1) return ToolResult.Fail("There's more than one", string.Join(", ", sticks.Select(d => $"{d.VolumeLabel} ({d.Name[..2]})")) + ": eject it from File Explorer");
            string letter = sticks[0].Name[..2], label = sticks[0].VolumeLabel.Length > 0 ? sticks[0].VolumeLabel : "The USB stick";
            await ctx.Ui.InvokeAsync(() =>
            {
                dynamic shell = Activator.CreateInstance(Type.GetTypeFromProgID("Shell.Application")!)!;
                shell.NameSpace(17).ParseName(letter + "\\").InvokeVerb("Eject");       // 17 = This PC; the same as "Eject" in Explorer
            });
            for (int i = 0; i < 12; i++)
            {
                await Task.Delay(500);
                if (await Task.Run(() => Sticks().All(d => d.Name[..2] != letter))) return new ToolResult(true, $"{label} can be pulled out now");
            }
            return ToolResult.Fail("Windows is still using it", "Close files that are open on it and try again");
        }
    }
}
