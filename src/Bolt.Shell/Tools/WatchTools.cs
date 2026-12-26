using System.Text.RegularExpressions;
using Bolt.Shell.Core;

namespace Bolt.Shell.Tools;

/// <summary>
/// Bolt Watch tools. The AI calls add_watch once to turn "tell me when Priya replies" into a watch; from then on
/// Tools/Watches.cs does the watching with Windows events, without the AI.
/// </summary>
public static class WatchTools
{
    public static IEnumerable<ITool> All() => [new AddWatch(), new ListWatches(), new RemoveWatch()];

    /// <summary>Actions that change the PC in a way that can't be taken back by itself: asked about when the watch is made.</summary>
    static readonly Regex PowerDo = new(@"\b(shut ?down|turn off (the )?(pc|computer|laptop)|power off|restart|reboot|sleep|hibernate)\b", RegexOptions.IgnoreCase);
    static readonly Regex RiskyDo = new(@"\b(delete|remove|recycle|bin|trash|close|quit|kill|sign out|log ?off|log ?out|uninstall)\b", RegexOptions.IgnoreCase);

    sealed class AddWatch : IRiskyTool
    {
        public string Name => "add_watch";
        public string Description =>
            "Bolt Watch: wait for something to happen on this PC and then tell the user and/or do something — \"tell me when Priya messages on WhatsApp\", " +
            "\"when the download finishes, shut down\", \"when my battery is at 20, dim the screen\", \"whenever a PDF lands in Downloads, move it to Documents\", " +
            "\"remind me at 5:30 pm\". It keeps watching after this request ends (also after a restart), without the AI. Don't do the action now.";
        public IReadOnlyList<ToolParam> Params =>
        [
            new("when", "What to wait for (back: the user returning to this PC, also for \"when I get home\")", Required: true, Choices: Watches.Kinds),
            new("app", "notification: the app it comes from (\"WhatsApp\"); app_open / app_close: the app (\"Chrome\", \"Euro Truck Simulator\")"),
            new("from", "notification: the sender or chat name as the notification shows it (\"Priya\")"),
            new("contains", "notification: words in it; download / new_file: part of the file name"),
            new("percent", "battery_below / battery_above: the level, 1-100"),
            new("folder", "new_file: the folder (\"downloads\", \"desktop\", or a full path); default Downloads"),
            new("kind", "download / new_file: pdf, image, video, music, document, zip, installer, or an extension"),
            new("at", "time: 24-hour HH:mm in the user's local time (\"17:30\"); for \"in 20 minutes\" work it out from the current time"),
            new("on", "time: the day as yyyy-MM-dd, unless it is simply the next time the clock shows \"at\"; for weekly ones the days (\"mon,thu\") with repeat true; for \"every hour\" \"every 60 min\", for the 5th of every month \"month 5\", for 14 March every year \"year 03-14\""),
            new("say", "What to tell the user when it happens, if not just the event (\"Time to leave for the gym\")"),
            new("do", "A command to run when it happens, written as the user would say it (\"turn on do not disturb and close chrome\"); empty to only tell"),
            new("file_action", "download / new_file only: move, copy or open the new file", Choices: ["move", "copy", "open"]),
            new("to", "file_action move/copy: the folder to put it in (\"documents\")"),
            new("repeat", "true for \"whenever\" / \"every time\" / \"every day\"; false (default) to stop after the first time", Choices: ["true", "false"]),
        ];

        public Risk RiskOf(ToolCall c) => PowerDo.IsMatch(c.Arg("do")) || RiskyDo.IsMatch(c.Arg("do")) ? Risk.Risky : Risk.Change;

        public Task<ToolResult> RunAsync(ToolCall c, ToolContext ctx) => Task.FromResult(Make(c, approved: false));

        public Task<(ToolResult? Problem, Prepared? Plan)> PrepareAsync(ToolCall c, ToolContext ctx)
        {
            var w = Build(c, approved: true, out var problem);
            if (problem is not null || w is null) return Task.FromResult<(ToolResult?, Prepared?)>((problem ?? ToolResult.Fail("I can't watch for that"), null));
            bool power = PowerDo.IsMatch(w.Do);
            string question = $"When {Event(w)}, {Lower(w.Do)}?";
            string detail = power
                ? "Bolt will count down 30 seconds first — say stop to cancel then"
                : "Bolt will still ask you yes or no before it does that";
            return Task.FromResult<(ToolResult?, Prepared?)>((null, new Prepared(question, detail, () => Task.FromResult(Make(c, approved: power)))));
        }

        static ToolResult Make(ToolCall c, bool approved)
        {
            var w = Build(c, approved, out var problem);
            if (problem is not null || w is null) return problem ?? ToolResult.Fail("I can't watch for that");
            var (ok, why) = Watches.Add(w);
            if (!ok) return ToolResult.Fail(why);
            UndoStack.Push($"stop watching for {w.Short}", () => Task.FromResult(Watches.Remove(w.Id) is not null
                ? new ToolResult(true, $"Stopped watching for {w.Short}") : ToolResult.Fail("That watch is already gone")));
            string then = w.Do.Length > 0 ? $"I'll {Lower(w.Do)}" : w.FileAction.Length > 0 ? $"I'll {w.FileAction} it{(w.To.Length > 0 ? $" to {Folder(w.To)}" : "")}" : "I'll tell you";
            string note = Note(w);
            return new ToolResult(true, $"Watching for {w.Short}", $"{then}{(w.Repeat ? " every time" : "")}{(note.Length > 0 ? $" · {note}" : "")}");
        }

        /// <summary>Checks and normalises the AI's arguments into a watch.</summary>
        static Watch? Build(ToolCall c, bool approved, out ToolResult? problem)
        {
            problem = null;
            string when = c.Arg("when").ToLowerInvariant();
            if (!Watches.Kinds.Contains(when)) { problem = ToolResult.Fail("I can't watch for that", $"I can watch: {string.Join(", ", Watches.Kinds)}"); return null; }
            string app = c.Arg("app"), from = c.Arg("from"), contains = c.Arg("contains"), folder = c.Arg("folder"), kind = c.Arg("kind"),
                   at = c.Arg("at"), say = c.Arg("say"), doIt = c.Arg("do"), fa = c.Arg("file_action").ToLowerInvariant(), to = c.Arg("to");
            int.TryParse(Regex.Match(c.Arg("percent"), @"\d+").Value, out int pct);
            bool repeat = c.Arg("repeat").Equals("true", StringComparison.OrdinalIgnoreCase);
            string on = when == "time" ? c.Arg("on").Trim().ToLowerInvariant() : "";
            if (Watches.Day(on) is null && Watches.Days(on).Count == 0 && Watches.Every(on) is null && Watches.Dated(on) is null) on = "";
            if (Watches.Every(on) is not null || Watches.Dated(on) is not null) repeat = true;

            if (Memory.Secret.IsMatch($"{say} {doIt} {contains}") && !(when == "time" && doIt.Length == 0 && !say.Any(char.IsDigit)))      // "remind me to change my password" is fine { problem = ToolResult.Fail("I won't watch for or type passwords, PINs or card details"); return null; }
            if (doIt.Length > 300 || say.Length > 200) { problem = ToolResult.Fail("That's too long", "Keep it to one short sentence"); return null; }
            if (Regex.IsMatch(doIt, @"\b(watch|tell me when|whenever|remind me)\b", RegexOptions.IgnoreCase)) { problem = ToolResult.Fail("A watch can't make another watch"); return null; }
            switch (when)
            {
                case "notification" when app.Length == 0 && from.Length == 0 && contains.Length == 0:
                    problem = ToolResult.Fail("Which notification?", "Say who it's from, which app, or what it says"); return null;
                case "notification" when !Settings.Notifications:
                    problem = ToolResult.Fail("Notifications are off in Bolt", "Turn on Settings › Notifications so Bolt can see them"); return null;
                case "download" when !Settings.Downloads:
                    problem = ToolResult.Fail("Download tracking is off in Bolt", "Turn on Settings › Utilities › Downloads"); return null;
                case "battery_below" or "battery_above" when pct is < 1 or > 100:
                    problem = ToolResult.Fail("Which battery level?", "Say a percent from 1 to 100"); return null;
                case "battery_below" or "battery_above" or "charger_in" or "charger_out" when Windows.System.Power.PowerManager.BatteryStatus == Windows.System.Power.BatteryStatus.NotPresent:
                    problem = ToolResult.Fail("This PC has no battery"); return null;
                case "app_open" or "app_close" when app.Length == 0:
                    problem = ToolResult.Fail("Which app?"); return null;
                case "new_file" when Watches.FolderPath(folder) is not { } d || !System.IO.Directory.Exists(d):
                    problem = ToolResult.Fail($"I can't find the {folder} folder"); return null;
                case "time" when !TimeSpan.TryParse(at, out var t) || t < TimeSpan.Zero || t >= TimeSpan.FromDays(1):
                    problem = ToolResult.Fail("What time?", "Say a time like 5:30 pm"); return null;
                case "time" when Watches.Day(on) is { } past && past + TimeSpan.Parse(at) < DateTime.Now.AddSeconds(-30):
                    problem = ToolResult.Fail("That time is already over", $"{Watches.SayTime(at)}{Watches.SayDay(on, false, DateTime.Now)}"); return null;
            }
            if (fa.Length > 0 && when is not ("download" or "new_file")) { problem = ToolResult.Fail("Only new files can be moved, copied or opened"); return null; }
            if (fa is "move" or "copy" && to.Length == 0) { problem = ToolResult.Fail($"{char.ToUpper(fa[0])}{fa[1..]} it where?"); return null; }
            if (fa is "move" or "copy" && ChangeFolder(to) is null) { problem = ToolResult.Fail($"I can't find the {to} folder"); return null; }
            if (fa is "move" or "copy") to = ChangeFolder(to)!;   // kept as a full path: the file goes exactly there later
            if (when == "time") at = TimeSpan.Parse(at).ToString(@"hh\:mm");
            if (when is "app_open" or "app_close") app = Regex.Replace(app, @"\s*\([^)]*\)|\.exe$", "", RegexOptions.IgnoreCase).Trim();
            if (when == "new_file" && folder.Length == 0) folder = "downloads";
            string spoken = ToolRegistry.CurrentRequest;
            return new Watch(Guid.NewGuid().ToString("N")[..8], spoken, when, app, from, contains, pct, folder, kind, at, say, doIt, fa, to,
                (repeat || Watches.Days(on).Count > 0) && Watches.Day(on) is null || (when == "time" && on.Length == 0 && Regex.IsMatch(spoken, @"\bevery ?day|daily|every (morning|evening|night)\b", RegexOptions.IgnoreCase)),
                approved && PowerDo.IsMatch(doIt), DateTime.Now, On: on);
        }

        /// <summary>The folder a new file should go to: a full path, a known folder, or a folder of that name in the usual places.</summary>
        static string? ChangeFolder(string to)
        {
            if (System.IO.Path.IsPathRooted(to)) return System.IO.Directory.Exists(to) ? to : null;
            if (Watches.FolderPath(to) is { } d && System.IO.Directory.Exists(d)) return d;
            string name = Regex.Replace(to, @"^(my|the)\s+|\s+(folder|directory)$", "", RegexOptions.IgnoreCase).Trim();
            foreach (var root in new[] { Environment.SpecialFolder.MyDocuments, Environment.SpecialFolder.Desktop, Environment.SpecialFolder.MyPictures,
                                         Environment.SpecialFolder.MyMusic, Environment.SpecialFolder.MyVideos, Environment.SpecialFolder.UserProfile })
            {
                string p = System.IO.Path.Combine(Environment.GetFolderPath(root), name);
                if (System.IO.Directory.Exists(p)) return p;
            }
            string dl = System.IO.Path.Combine(KnownFolders.Downloads, name);
            return System.IO.Directory.Exists(dl) ? dl : null;
        }

        /// <summary>Something the user should know right away ("Chrome is already open").</summary>
        static string Note(Watch w)
        {
            try
            {
                switch (w.When)
                {
                    case "battery_below":
                        int p = Windows.System.Power.PowerManager.RemainingChargePercent;
                        return p <= w.Percent ? $"it's at {p}% now, so I'll tell you the next time it drops to {w.Percent}%" : $"it's at {p}% now";
                    case "battery_above":
                        int q = Windows.System.Power.PowerManager.RemainingChargePercent;
                        return q >= w.Percent ? $"it's already at {q}%, so I'll tell you the next time it gets there" : $"it's at {q}% now";
                    case "app_open" when WindowTools.Find(w.App, titles: false) is not null:
                        return $"{w.App} is open now, so I'll tell you the next time it opens";
                    case "app_close" when WindowTools.Find(w.App, titles: false) is null:
                        return $"{w.App} isn't open now";
                    case "time":
                        if (Watches.Every(w.On) is { } min) return $"the first one at {DateTime.Now.AddMinutes(min):h:mm tt}, while you're at this PC";
                        return $"at {Watches.SayTime(w.At)}{Watches.SayDay(w.On, w.Repeat, DateTime.Now)}";
                    case "online" or "offline":
                        return "";
                }
            }
            catch { }
            return "";
        }
    }

    sealed class ListWatches : ITool
    {
        public string Name => "list_watches";
        public string Description => "List what Bolt Watch is waiting for.";
        public IReadOnlyList<ToolParam> Params => [new("kind", "alarm or reminder, if the user asked only about those", Choices: ["alarm", "reminder"])];
        public Risk RiskOf(ToolCall c) => Risk.Safe;

        public Task<ToolResult> RunAsync(ToolCall c, ToolContext ctx)
        {
            var all = Watches.All();
            if (c.Arg("kind") is "alarm" or "reminder")
            {
                bool alarm = c.Arg("kind") == "alarm";
                var mine = all.Where(w => w.When == "time" && w.Do.Length == 0 && IsAlarm(w) == alarm && Watches.NextTime(w) is not null).OrderBy(Watches.NextTime).ToList();
                if (mine.Count == 0) return Task.FromResult(new ToolResult(true, $"You have no {c.Arg("kind")}s", alarm ? "Say: wake me up at 7" : "Say: remind me at 5 to call mom"));
                var said = mine.Take(4).Select(w => Watches.Every(w.On) is { } min ? $"{Lower(w.Say)} {Watches.SayEvery(min)}" : $"{(alarm || w.Say is "" or "Your reminder" ? "" : Lower(w.Say) + " at ")}{Watches.SayTime(w.At)}{(w.On.Length > 0 || w.Repeat ? Watches.SayDay(w.On, w.Repeat, DateTime.Now) : Watches.NextTime(w)!.Value.Date > DateTime.Today ? " tomorrow" : " today")}").ToList();
                return Task.FromResult(new ToolResult(true, $"You have {(mine.Count == 1 ? alarm ? "an alarm" : "one reminder" : $"{mine.Count} {c.Arg("kind")}s")}{(alarm && mine.Count == 1 ? " at" : ":")} {string.Join("; ", said)}{(mine.Count > 4 ? $"; and {mine.Count - 4} more" : "")}"));
            }
            if (all.Count == 0) return Task.FromResult(new ToolResult(true, "I'm not watching for anything", "Say \"tell me when …\""));
            var each = all.Select(w => w.Short + (w.Repeat && w.When != "time" ? " (every time)" : "") + (w.When == "time" && w.Say.Length > 0 ? $", {Lower(w.Say)}" : "")).ToList();
            string count = all.Count == 1 ? "Watching for 1 thing" : $"Watching for {all.Count} things";
            return Task.FromResult(all.Count <= 3 ? new ToolResult(true, $"{count}: {string.Join("; ", each)}") : new ToolResult(true, count, string.Join("; ", each)));
        }
    }

    sealed class RemoveWatch : ITool
    {
        public string Name => "remove_watch";
        public string Description => "Stop a Bolt Watch, by words from it (\"priya\", \"battery\", \"the download\"), or \"all\".";
        public IReadOnlyList<ToolParam> Params => [new("which", "Words from the watch, or \"all\"", Required: true)];
        public Risk RiskOf(ToolCall c) => Risk.Change;

        public Task<ToolResult> RunAsync(ToolCall c, ToolContext ctx)
        {
            string which = c.Arg("which");
            if (Regex.IsMatch(which, @"^(all|everything|all of them|every ?thing|all watches|all the watches)$", RegexOptions.IgnoreCase))
            {
                var before = Watches.All();
                if (before.Count == 0) return Task.FromResult(new ToolResult(true, "I wasn't watching for anything"));
                Watches.RemoveAll();
                UndoStack.Push("stop all watches", () => { foreach (var w in before) Watches.Add(w); return Task.FromResult(new ToolResult(true, "Watching again")); });
                return Task.FromResult(new ToolResult(true, before.Count == 1 ? "Stopped 1 watch" : $"Stopped all {before.Count} watches"));
            }
            // "cancel my alarm", "delete all my reminders"
            var kind = Regex.Match(which, @"^(all )?(alarm|reminder)(s)?$", RegexOptions.IgnoreCase);
            var hits = kind.Success
                ? Watches.All().Where(w => w.When == "time" && w.Do.Length == 0 && IsAlarm(w) == kind.Groups[2].Value.StartsWith("a", StringComparison.OrdinalIgnoreCase)).ToList()
                : Watches.Matching(which);
            if (kind.Success && hits.Count == 0) return Task.FromResult(ToolResult.Fail($"You have no {kind.Groups[2].Value.ToLowerInvariant()}s"));
            if (kind.Success && hits.Count > 1 && (kind.Groups[1].Success || kind.Groups[3].Success))
            {
                foreach (var w in hits) Watches.Remove(w.Id);
                UndoStack.Push("cancel them", () => { foreach (var w in hits) Watches.Add(w); return Task.FromResult(new ToolResult(true, "They're back")); });
                return Task.FromResult(new ToolResult(true, $"Cancelled {hits.Count} {kind.Groups[2].Value.ToLowerInvariant()}s"));
            }
            if (hits.Count == 0) return Task.FromResult(ToolResult.Fail($"I'm not watching for “{which}”", Watches.All().Count == 0 ? "Nothing is being watched" : "Say \"what are you watching\""));
            if (hits.Count > 1) return Task.FromResult(ToolResult.Fail("Which one?", string.Join("; ", hits.Select(w => w.Short))));
            var gone = Watches.Remove(hits[0].Id)!;
            UndoStack.Push($"watch for {gone.Short} again", () => Task.FromResult(Watches.Add(gone).Ok
                ? new ToolResult(true, $"Watching for {gone.Short} again") : ToolResult.Fail("Couldn't undo")));
            bool timed = gone.When == "time" && gone.Do.Length == 0;
            return Task.FromResult(new ToolResult(true, !timed ? $"Stopped watching for {gone.Short}" : $"{(IsAlarm(gone) ? "Alarm" : "Reminder")} for {gone.Short} cancelled", timed && !IsAlarm(gone) ? gone.Say : ""));
        }
    }

    public static bool IsAlarm(Watch w) => w.Say is "Your alarm" or "Time to wake up";

    static string Event(Watch w) => w.When switch
    {
        "download" => w.Contains.Length > 0 ? $"{w.Contains} finishes downloading" : "the download finishes",
        "battery_below" => $"the battery drops to {w.Percent}%",
        "battery_above" => $"the battery charges to {w.Percent}%",
        "app_open" => $"{w.App} opens",
        "app_close" => $"{w.App} closes",
        "time" => $"it's {Watches.SayTime(w.At)}{Watches.SayDay(w.On, false, DateTime.Now)}",
        "online" => "the internet is back",
        "offline" => "the internet goes down",
        "back" => "you're back at this PC",
        "charger_in" => "the charger is plugged in",
        "charger_out" => "the charger is unplugged",
        "new_file" => $"a new file lands in {Watches.FolderLabel(w.Folder)}",
        _ => $"{w.Short} arrives",
    };

    /// <summary>"C:\Users\me\Documents\hard sandbox" → "hard sandbox".</summary>
    internal static string Folder(string path) => System.IO.Path.GetFileName(path.TrimEnd(System.IO.Path.DirectorySeparatorChar)) is { Length: > 0 } n ? n : path;

    static string Lower(string s) => s.Length == 0 ? s : char.ToLowerInvariant(s[0]) + s[1..];

    /// <summary>The Settings switches watches depend on (set by App at start and on change).</summary>
    public static class Settings
    {
        public static bool Notifications = true, Downloads = true;
    }
}
