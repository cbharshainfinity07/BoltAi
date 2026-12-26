using System.Diagnostics;
using System.Globalization;
using System.Net.Http;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Bolt.Shell.Core;
using Bolt.Shell.Sense;
using Microsoft.Win32;
using Serilog;

namespace Bolt.Shell.Tools;

/// <summary>Things people ask a voice assistant every day: money in another currency, lists, the calendar, notifications and this PC itself.</summary>
public static class EverydayTools
{
    public static IEnumerable<ITool> All() => [new Money(), new Lists(), new CalendarTool(), new Notifications(), new AboutPc(), new MyDay()];

    static readonly HttpClient Http = new(Core.SteadyHttp.Packed()) { Timeout = TimeSpan.FromSeconds(8) };

    /// <summary>
    /// Reference rates of central banks from Frankfurter (frankfurter.dev: open source, no key, no limits, keeps no request logs). Only the two
    /// currency codes are sent, never the amount.
    /// </summary>
    sealed class Money : ITool
    {
        public string Name => "convert_money";
        public string Description => "Converts an amount of money between currencies at the latest central bank rate (use this, not web_answer).";
        public IReadOnlyList<ToolParam> Params =>
        [
            new("amount", "The number (\"100\"); empty = 1"),
            new("from", "Currency code (\"USD\")", Required: true),
            new("to", "Currency code (\"INR\"); empty = the user's own currency"),
        ];
        public Risk RiskOf(ToolCall c) => Risk.Safe;

        public async Task<ToolResult> RunAsync(ToolCall c, ToolContext ctx)
        {
            string from = Currencies.Code(c.Arg("from")) ?? c.Arg("from").ToUpperInvariant(), to = c.Arg("to").Length == 0 ? Currencies.Here : Currencies.Code(c.Arg("to")) ?? c.Arg("to").ToUpperInvariant();
            if (!Regex.IsMatch(from + to, "^[A-Z]{6}$")) return ToolResult.Fail("Which currencies?", "Say: 100 dollars in rupees");
            if (from == to) return ToolResult.Fail("That's the same currency", "Say which one to convert to");
            if (!double.TryParse(c.Arg("amount").Replace(",", ""), NumberStyles.Number, CultureInfo.InvariantCulture, out double n)) n = 1;
            try
            {
                var j = JsonNode.Parse(await Http.GetStringAsync($"https://api.frankfurter.dev/v2/rates?base={from}&quotes={to}")) as JsonArray;
                if (j is not { Count: > 0 } || j[0]?["rate"]?.GetValue<double>() is not { } rate) return ToolResult.Fail("I don't know that currency", $"{from} or {to}");
                var day = DateTime.Parse(j[0]!["date"]!.GetValue<string>(), CultureInfo.InvariantCulture);
                return new ToolResult(true, $"{Currencies.Say(n, from)} is about {Currencies.Say(n * rate, to)}", $"Central bank rate of {day.ToString("d MMMM", CultureInfo.InvariantCulture)}; banks and cards charge a little more");
            }
            catch (HttpRequestException ex) when (ex.StatusCode is System.Net.HttpStatusCode.NotFound or System.Net.HttpStatusCode.UnprocessableEntity or System.Net.HttpStatusCode.BadRequest)
            {
                return ToolResult.Fail("I don't know that currency", $"{from} or {to}");
            }
            catch (Exception ex)
            {
                Log.Warning("Money: failed ({Err})", ex.Message);
                return ToolResult.Fail("I couldn't get the exchange rate", "The rate service didn't answer");
            }
        }
    }

    /// <summary>"Shopping list: milk, eggs": one note per list, so it's also in Bolt's notes, where it can be changed by hand. Stays on this PC.</summary>
    sealed class Lists : ITool
    {
        public string Name => "my_list";
        public string Description => "The user's own lists (shopping list, to-do list, packing list): read one, add things, take things off, or empty it.";
        public IReadOnlyList<ToolParam> Params =>
        [
            new("list", "Which list: \"shopping\", \"to-do\", \"packing\"", Required: true),
            new("action", "read (default), add, remove or clear", Choices: ["read", "add", "remove", "clear"]),
            new("items", "add / remove: the things, comma separated (\"milk, brown bread\")"),
        ];
        public Risk RiskOf(ToolCall c) => c.Arg("action") is "" or "read" ? Risk.Safe : Risk.Change;

        public Task<ToolResult> RunAsync(ToolCall c, ToolContext ctx) => ctx.Ui.InvokeAsync(() => Run(c)).Task;

        static ToolResult Run(ToolCall c)
        {
            if (NotesStore.Latest is not { } notes) return ToolResult.Fail("Notes aren't ready");
            string name = Regex.Replace(c.Arg("list").ToLowerInvariant(), @"^(my|the)\s+|\s*\blist$", "").Trim();
            name = name is "to do" or "todo" or "task" or "tasks" ? "to-do" : name is "grocery" or "groceries" or "" ? "shopping" : name;
            string title = char.ToUpperInvariant(name[0]) + name[1..] + " list", start = title + ": ";
            var note = notes.Items.FirstOrDefault(n => n.Text.StartsWith(start.TrimEnd(), StringComparison.OrdinalIgnoreCase));
            var have = note is null ? [] : Split(note.Text[start.TrimEnd().Length..]);
            var items = Split(c.Arg("items"));
            var before = have.ToList();
            void Save(List<string> now)
            {
                if (now.Count == 0 && note is not null) notes.Delete(note.Id);
                else if (now.Count > 0) notes.Save(note?.Id, start + string.Join(", ", now));
            }
            void CanUndo() => UndoStack.Push($"change your {name} list", () =>
            {
                note = notes.Items.FirstOrDefault(n => n.Text.StartsWith(start.TrimEnd(), StringComparison.OrdinalIgnoreCase));
                Save(before);
                return Task.FromResult(new ToolResult(true, $"Your {name} list is as it was", before.Count == 0 ? "Empty" : And(before)));
            });
            switch (c.Arg("action"))
            {
                case "add":
                    if (items.Count == 0) return ToolResult.Fail("What should I add?", $"Say: add milk to my {name} list");
                    var fresh = items.Where(x => !have.Contains(x, StringComparer.OrdinalIgnoreCase)).ToList();
                    if (fresh.Count == 0) return new ToolResult(true, $"{Cap(And(items))} {(items.Count == 1 ? "is" : "are")} already on your {name} list", Size(have.Count));
                    Save([.. have, .. fresh]); CanUndo();
                    return new ToolResult(true, $"Added {And(fresh)} to your {name} list", Size(have.Count + fresh.Count));
                case "remove":
                    var gone = have.Where(h => items.Any(x => Same(h, x))).ToList();
                    if (gone.Count == 0) return ToolResult.Fail($"{Cap(And(items))} isn't on your {name} list", have.Count == 0 ? "The list is empty" : And(have));
                    Save([.. have.Except(gone)]); CanUndo();
                    return new ToolResult(true, $"Took {And(gone)} off your {name} list", have.Count == gone.Count ? "The list is empty now" : And([.. have.Except(gone)]));
                case "clear":
                    if (have.Count == 0) return new ToolResult(true, $"Your {name} list is already empty");
                    Save([]); CanUndo();
                    return new ToolResult(true, $"Your {name} list is empty now", $"It had {And(have)}. Say undo to get it back");
                default:
                    return have.Count == 0 ? new ToolResult(true, $"Your {name} list is empty", $"Say: add milk to my {name} list")
                        : new ToolResult(true, $"On your {name} list: {And(have)}", Size(have.Count));
            }
        }

        static string Size(int n) => n == 1 ? "1 thing on it" : $"{n} things on it";
        static string Cap(string s) => s.Length == 0 ? "That" : char.ToUpperInvariant(s[0]) + s[1..];
        static List<string> Split(string s) => [.. Regex.Split(s, @"\s*[,;\n]\s*|\s+and\s+").Select(x => Regex.Replace(x.Trim(' ', '.', '-', '•'), @"^(and|some)\s+", "")).Where(x => x.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase)];
        static bool Same(string a, string b) => Bare(a) == Bare(b);
        static string Bare(string s) => Regex.Replace(s.ToLowerInvariant(), @"^(the|a|an|some)\s+|s$", "");
    }

    /// <summary>What's on the Windows calendar. Not given to the AI: whom the user meets stays on this PC.</summary>
    sealed class CalendarTool : ITool
    {
        public string Name => "calendar";
        public string Description => "What's on the user's calendar.";
        public bool ForAi => false;
        public IReadOnlyList<ToolParam> Params => [new("day", "next, today, tomorrow, week, or yyyy-MM-dd", Required: true)];
        public Risk RiskOf(ToolCall c) => Risk.Safe;

        public async Task<ToolResult> RunAsync(ToolCall c, ToolContext ctx)
        {
            string day = c.Arg("day");
            var now = DateTime.Now;
            var from = day == "tomorrow" ? now.Date.AddDays(1) : Watches.Day(day) ?? now;
            var until = day switch { "next" => now.AddDays(30), "week" => now.Date.AddDays(7), _ => from.Date.AddDays(1) };
            if (await CalendarSense.Read(from, until) is not { } all)
                return CalendarLink.On ? ToolResult.Fail("I can't reach your calendar right now", "Check the internet connection")
                    : ToolResult.Fail("I don't know your calendar yet", "Connect Google, Outlook or iCloud in Bolt's Settings › Utilities, Calendar link");
            string when = day switch { "today" => "today", "tomorrow" => "tomorrow", "week" => "in the next 7 days", "next" => "in the next 30 days", _ => "on " + from.ToString("dddd d MMMM", CultureInfo.InvariantCulture) };
            if (all.Count == 0) return new ToolResult(true, $"Nothing on your calendar {when}", "");
            static string At(DateTime t) => t.ToString("h:mm tt", CultureInfo.InvariantCulture);
            string Day(DateTime d) => d.Date == now.Date ? "today" : d.Date == now.Date.AddDays(1) ? "tomorrow" : "on " + d.ToString("dddd d MMMM", CultureInfo.InvariantCulture);
            if (day == "next")
            {
                var e = all.FirstOrDefault(x => !x.AllDay && x.Start > now) is { Subject: not null } timed ? timed : all[0];
                return new ToolResult(true, $"{e.Subject} {Day(e.Start)}{(e.AllDay ? "" : $" at {At(e.Start)}")}", e.Place);
            }
            var lines = all.Take(6).Select(e => $"{e.Subject}{(e.AllDay ? "" : $" at {At(e.Start)}")}{(day == "week" ? " " + Day(e.Start) : "")}").ToList();
            string more = all.Count > 6 ? $", and {all.Count - 6} more" : "";
            return new ToolResult(true, $"{(all.Count == 1 ? "One thing" : $"{all.Count} things")} {when}: {(more.Length > 0 ? string.Join(", ", lines) + more : And(lines))}");
        }
    }

    /// <summary>
    /// Reads out what came in: the last 50 notifications, which Bolt keeps in memory. Not given to the AI: other people's messages stay on this PC.
    /// What Settings hides on the island ("Preview hidden") isn't read out either.
    /// </summary>
    sealed class Notifications : ITool
    {
        public string Name => "read_notifications";
        public string Description => "Reads the newest notifications.";
        public bool ForAi => false;
        public IReadOnlyList<ToolParam> Params => [new("from", "a person or an app"), new("last", "true = only the newest one")];
        public Risk RiskOf(ToolCall c) => Risk.Safe;

        public Task<ToolResult> RunAsync(ToolCall c, ToolContext ctx)
        {
            string from = c.Arg("from");
            bool Is(string s) => s.Contains(from, StringComparison.OrdinalIgnoreCase);
            var all = NotifySense.History.Where(n => from.Length == 0 || Is(n.App) || Is(n.Title)).ToList();
            if (all.Count == 0)
                return Task.FromResult(!WatchTools.Settings.Notifications ? ToolResult.Fail("Notifications are off in Bolt", "Turn them on in Settings › Notifications")
                    : !NotifySense.Status.StartsWith("On") ? ToolResult.Fail("I can't see your notifications", NotifySense.Status)
                    : new ToolResult(true, from.Length > 0 ? $"Nothing from {char.ToUpperInvariant(from[0])}{from[1..]}" : "No new notifications", "Since Bolt started"));
            static string One(NotifyItem n)
            {
                bool own = n.Title.Equals(n.App, StringComparison.OrdinalIgnoreCase);
                string body = n.Hidden ? "the text is hidden" : n.Body.Length > 160 ? n.Body[..160].TrimEnd() + "…" : n.Body;
                return $"{(own ? n.App : $"{n.Title} on {n.App}")}{(body.Length > 0 ? ": " + body.TrimEnd('.', ' ') : "")}";
            }
            string Ago(DateTime t) => (DateTime.Now - t) is var d && d.TotalMinutes < 1.5 ? "just now" : d.TotalMinutes < 60 ? $"{d.TotalMinutes:0} minutes ago" : t.ToString("h:mm tt", CultureInfo.InvariantCulture);
            if (c.Arg("last") == "true" || all.Count == 1) return Task.FromResult(new ToolResult(true, One(all[0]), Ago(all[0].Time)));
            return Task.FromResult(new ToolResult(true, $"{all.Count} notifications{(from.Length > 0 ? $" from {char.ToUpperInvariant(from[0])}{from[1..]}" : "")}. {string.Join(". ", all.Take(3).Select(One))}{(all.Count > 3 ? $". And {all.Count - 3} older ones" : "")}", Ago(all[0].Time)));
        }
    }

    /// <summary>
    /// "Good morning" and "how does my day look": the time, the weather, the calendar and today's reminders in a few sentences.
    /// Put together here, without the AI: a calendar stays on this PC. On a locked PC only what anybody may know.
    /// </summary>
    sealed class MyDay : ITool
    {
        public string Name => "my_day";
        public string Description => "The user's day at a glance.";
        public bool ForAi => false;
        public IReadOnlyList<ToolParam> Params => [new("greet", "true = after \"good morning\"")];
        public Risk RiskOf(ToolCall c) => Risk.Safe;

        public async Task<ToolResult> RunAsync(ToolCall c, ToolContext ctx)
        {
            var now = DateTime.Now;
            bool locked = LockedPc.Now, greet = c.Arg("greet") == "true";
            // all at once, and nobody waits for a slow service: what isn't there in time is left out
            var sky = Memory.City().Length == 0 ? Task.FromResult<string?>(null) : Soon(Weather(ctx));
            var plans = locked ? Task.FromResult<string?>(null) : Soon(Plans(now));
            await Task.WhenAll(sky, plans);
            var say = new List<string>();
            string name = locked ? "" : Memory.Facts().FirstOrDefault(f => f.Key.Equals("name", StringComparison.OrdinalIgnoreCase))?.Value.Split(' ')[0] ?? "";
            string hello = now.Hour switch { < 12 => "Good morning", < 17 => "Good afternoon", _ => "Good evening" };
            string time = $"It's {now.ToString("h:mm tt 'on' dddd d MMMM", CultureInfo.InvariantCulture)}";
            string title = greet ? $"{hello}{(name.Length > 0 ? $", {name}" : "")}" : time;
            if (greet) say.Add(time);
            if (sky.Result is { } w) say.Add(w);
            if (plans.Result is { } p) say.Add(p);
            if (!locked && Reminders(now) is { } r) say.Add(r);
            var power = Windows.System.Power.PowerManager.BatteryStatus;
            if (power == Windows.System.Power.BatteryStatus.Discharging && Windows.System.Power.PowerManager.RemainingChargePercent is < 25 and var left) say.Add($"The battery is at {left}%, so plug it in");
            return new ToolResult(true, $"{title}. {string.Join(". ", say)}", "");
        }

        static async Task<string?> Soon(Task<string?> t)
        {
            try { return await Task.WhenAny(t, Task.Delay(3500)) == t ? await t : null; }
            catch (Exception ex) { Log.Information("My day: left something out ({Err})", ex.Message); return null; }
        }

        static async Task<string?> Weather(ToolContext ctx) =>
            await WeatherTools.All().First(t => t.Name == "weather").RunAsync(new ToolCall("weather", ("day", "today"), ("ask", "sky")), ctx) is { Ok: true } r ? r.Title : null;

        static async Task<string?> Plans(DateTime now)
        {
            if (await CalendarSense.Read(now, now.Date.AddDays(1)) is not { } all) return null;
            var today = all.Where(e => e.AllDay || e.Start >= now.AddMinutes(-10)).ToList();
            if (today.Count == 0) return "Nothing on your calendar today";
            var lines = today.Take(4).Select(e => $"{e.Subject}{(e.AllDay ? "" : $" at {e.Start.ToString("h:mm tt", CultureInfo.InvariantCulture)}")}").ToList();
            return $"You have {(today.Count == 1 ? "one thing" : $"{today.Count} things")} today: {(today.Count > 4 ? string.Join(", ", lines) + $", and {today.Count - 4} more" : And(lines))}";
        }

        static string? Reminders(DateTime now)
        {
            var mine = Watches.All().Where(w => w.When == "time" && w.Do.Length == 0 && Watches.Every(w.On) is null && !WatchTools.IsAlarm(w) && Watches.NextTime(w) is { } at && at > now && at.Date == now.Date).OrderBy(Watches.NextTime).ToList();
            if (mine.Count == 0) return null;
            return $"I'll remind you {And([.. mine.Take(4).Select(w => $"at {Watches.SayTime(w.At)}: {(w.Say.Length > 0 ? char.ToLowerInvariant(w.Say[0]) + w.Say[1..] : "your reminder")}")])}";
        }
    }

    /// <summary>What this PC is, and what is making it slow.</summary>
    sealed class AboutPc : ITool
    {
        public string Name => "about_pc";
        public string Description => "Facts about this PC (memory, processor, graphics, Windows version, how long it has been on), or which apps use the most processor and memory right now (\"why is my laptop slow\").";
        public IReadOnlyList<ToolParam> Params => [new("what", "", Required: true, Choices: ["memory", "processor", "graphics", "windows", "uptime", "busy"])];
        public Risk RiskOf(ToolCall c) => Risk.Safe;

        [StructLayout(LayoutKind.Sequential)]
        struct Memory { public uint Size, Load; public ulong Total, Free, a, b, c, d, e; }
        [DllImport("kernel32")] static extern bool GlobalMemoryStatusEx(ref Memory m);

        static (double Total, double Free) Ram()
        {
            var m = new Memory { Size = (uint)Marshal.SizeOf<Memory>() };
            return GlobalMemoryStatusEx(ref m) ? (m.Total / 1073741824.0, m.Free / 1073741824.0) : (0, 0);
        }

        static string Reg(string key, string name) { using var k = Registry.LocalMachine.OpenSubKey(key); return k?.GetValue(name)?.ToString()?.Trim() ?? ""; }

        public Task<ToolResult> RunAsync(ToolCall c, ToolContext ctx) => Task.Run(async () =>
        {
            var (total, free) = Ram();
            string size = $"{Math.Ceiling(total - 0.3):0} GB";                  // a 16 GB laptop reports 15.7
            switch (c.Arg("what"))
            {
                case "memory": return new ToolResult(true, $"This PC has {size} of memory, and {free:0.#} GB of it is free", "");
                case "processor":
                    string cpu = Regex.Replace(Reg(@"HARDWARE\DESCRIPTION\System\CentralProcessor\0", "ProcessorNameString"), @"\((R|TM)\)|\bCPU\b|@.*$", "");
                    return new ToolResult(true, $"It's {(Regex.IsMatch(cpu, @"^\d+th|^[AEIOU]", RegexOptions.IgnoreCase) ? "an" : "a")} {Regex.Replace(cpu, @"\s+", " ").Trim()}, with {Environment.ProcessorCount} threads", "");
                case "graphics":
                    var cards = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Control\Class\{4d36e968-e325-11ce-bfc1-08002be10318}");
                    var names = cards?.GetSubKeyNames().Where(n => Regex.IsMatch(n, @"^\d{4}$")).Select(n => Reg($@"SYSTEM\CurrentControlSet\Control\Class\{{4d36e968-e325-11ce-bfc1-08002be10318}}\{n}", "DriverDesc"))
                        .Where(n => n.Length > 0 && !n.Contains("Basic") && !n.Contains("Virtual")).Select(n => Regex.Replace(n, @"\((R|TM)\)", "")).Distinct().ToList() ?? [];
                    return names.Count == 0 ? ToolResult.Fail("I couldn't find a graphics card") : new ToolResult(true, $"Graphics: {And(names)}", "");
                case "windows":
                    const string nt = @"SOFTWARE\Microsoft\Windows NT\CurrentVersion";
                    return new ToolResult(true, $"This is Windows {(Environment.OSVersion.Version.Build >= 22000 ? 11 : 10)}, version {Reg(nt, "DisplayVersion")}", $"Build {Environment.OSVersion.Version.Build}.{Reg(nt, "UBR")}");
                case "uptime":
                    var on = TimeSpan.FromMilliseconds(Environment.TickCount64);
                    string d = on.Days > 0 ? $"{on.Days} day{(on.Days == 1 ? "" : "s")}" : "", h = on.Hours > 0 ? $"{on.Hours} hour{(on.Hours == 1 ? "" : "s")}" : "", min = on.Days == 0 && on.Minutes > 0 ? $"{on.Minutes} minute{(on.Minutes == 1 ? "" : "s")}" : "";
                    return new ToolResult(true, $"It's been on for {And([.. new[] { d, h, min }.Where(x => x.Length > 0).DefaultIfEmpty("less than a minute")])}", on.Days >= 7 ? "A restart now and then helps" : "");
                case "network": return new ToolResult(true, NetworkSense.Said(), "");                       // its name is for Bolt's own rules only, too
                case "public address" or "address":                                                      // only for Bolt's own rules, never for the AI
                    var ip = NetworkInterface.GetAllNetworkInterfaces().Where(n => n.OperationalStatus == OperationalStatus.Up && n.GetIPProperties().GatewayAddresses.Any(g => g.Address.AddressFamily == AddressFamily.InterNetwork && !g.Address.Equals(System.Net.IPAddress.Any)))
                        .SelectMany(n => n.GetIPProperties().UnicastAddresses).FirstOrDefault(a => a.Address.AddressFamily == AddressFamily.InterNetwork)?.Address.ToString();
                    return ip is null ? ToolResult.Fail("This PC isn't on a network") : c.Arg("what").StartsWith("public")
                        ? ToolResult.Fail("I don't know your public address", $"Your router has it. On your own network this PC is {ip}") : new ToolResult(true, $"This PC's address on your network is {ip}", "");
                default:
                    var before = Times();
                    var clock = Stopwatch.StartNew();
                    await Task.Delay(800);
                    var after = Times();
                    double room = clock.Elapsed.TotalMilliseconds * Environment.ProcessorCount;
                    var use = after.GroupBy(x => x.Value.Name).Select(g => (Name: g.Key, Cpu: g.Sum(x => before.TryGetValue(x.Key, out var b) ? (x.Value.Cpu - b.Cpu).TotalMilliseconds : 0) / room * 100, Gb: g.Sum(x => x.Value.Bytes) / 1073741824.0)).ToList();
                    double all = Math.Min(100, use.Sum(u => u.Cpu));
                    var hungry = use.Where(u => u.Cpu >= 8).OrderByDescending(u => u.Cpu).Take(2).Select(u => $"{u.Name} uses {u.Cpu:0}% of the processor").ToList();
                    var fat = use.OrderByDescending(u => u.Gb).First();
                    bool full = total > 0 && free / total < 0.15;
                    string state = $"Processor {all:0}% busy, {free:0.#} of {size} memory free";
                    if (hungry.Count > 0) return new ToolResult(true, $"{And(hungry)}{(full ? $", and memory is nearly full: {fat.Name} takes {fat.Gb:0.#} GB" : "")}", state);
                    if (full) return new ToolResult(true, $"Memory is nearly full: only {free:0.#} of {size} is free, and {fat.Name} takes {fat.Gb:0.#} GB", state);
                    return new ToolResult(true, $"Nothing is slowing it down right now: the processor is {all:0}% busy and {free:0.#} of {size} memory is free. {fat.Name} takes the most, {fat.Gb:0.#} GB", state);
            }
        });

        static Dictionary<int, (string Name, TimeSpan Cpu, long Bytes)> Times()
        {
            var d = new Dictionary<int, (string, TimeSpan, long)>();
            foreach (var p in Process.GetProcesses())
                using (p)
                    try { if (p.Id > 4) d[p.Id] = (Friendly(p.ProcessName), p.TotalProcessorTime, p.WorkingSet64); }
                    catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException) { }      // Windows' own protected ones
            return d;
        }

        static string Friendly(string n) => n.ToLowerInvariant() switch
        {
            "msedge" => "Edge", "msedgewebview2" => "Edge WebView", "chrome" => "Chrome", "code" => "Visual Studio Code", "winword" => "Word", "powerpnt" => "PowerPoint", "explorer" => "Explorer",
            "msmpeng" => "Windows Security", "python" => "Python", "dwm" => "the Windows desktop", "searchindexer" => "Windows Search",
            _ => n.Length > 0 && n == n.ToLowerInvariant() ? char.ToUpperInvariant(n[0]) + n[1..] : n,
        };
    }

    static string And(IReadOnlyList<string> x) => x.Count switch { 0 => "", 1 => x[0], _ => string.Join(", ", x.SkipLast(1)) + " and " + x[^1] };
}

/// <summary>Currencies as people say them.</summary>
public static class Currencies
{
    static readonly (string Rx, string Code, string One, string Many)[] All =
    [
        (@"canad(?:ian|a) dollars?|cad", "CAD", "Canadian dollar", "Canadian dollars"), (@"australian? dollars?|aud", "AUD", "Australian dollar", "Australian dollars"),
        (@"singapore(?:an)? dollars?|sgd", "SGD", "Singapore dollar", "Singapore dollars"), (@"new zealand dollars?|nzd", "NZD", "New Zealand dollar", "New Zealand dollars"),
        (@"hong ?kong dollars?|hkd", "HKD", "Hong Kong dollar", "Hong Kong dollars"), (@"(?:(?:us|u\.s\.|american) )?dollars?|usd|bucks", "USD", "dollar", "dollars"),
        (@"sri lankan rupees?|lkr", "LKR", "Sri Lankan rupee", "Sri Lankan rupees"), (@"pakistani? rupees?|pkr", "PKR", "Pakistani rupee", "Pakistani rupees"),
        (@"nepal(?:i|ese)? rupees?|npr", "NPR", "Nepali rupee", "Nepali rupees"), (@"(?:indian )?rupees?|inr|rs", "INR", "rupee", "rupees"), (@"euros?|eur", "EUR", "euro", "euros"),
        (@"(?:british )?pounds?(?: sterling)?|gbp|quid", "GBP", "pound", "pounds"), (@"(?:japanese )?yen|jpy", "JPY", "yen", "yen"),
        (@"(?:chinese )?yuan|renminbi|rmb|cny", "CNY", "yuan", "yuan"), (@"(?:uae |emirati |dubai )?dirhams?|aed", "AED", "dirham", "dirhams"), (@"(?:saudi )?riyals?|sar", "SAR", "riyal", "riyals"),
        (@"qatari riyals?|qar", "QAR", "Qatari riyal", "Qatari riyals"), (@"omani ri[yi]?als?|omr", "OMR", "Omani rial", "Omani rials"), (@"(?:kuwaiti )?dinars?|kwd", "KWD", "Kuwaiti dinar", "Kuwaiti dinars"),
        (@"(?:swiss )?francs?|chf", "CHF", "Swiss franc", "Swiss francs"), (@"(?:south )?korean won|krw|won", "KRW", "won", "won"), (@"(?:malaysian )?ringgits?|myr", "MYR", "ringgit", "ringgit"),
        (@"(?:thai )?bahts?|thb", "THB", "baht", "baht"), (@"(?:russian )?rou?bles?|rub", "RUB", "rouble", "roubles"), (@"(?:bangladeshi )?takas?|bdt", "BDT", "taka", "taka"),
        (@"(?:indonesian )?rupiahs?|idr", "IDR", "rupiah", "rupiah"), (@"(?:south african )?rands?|zar", "ZAR", "rand", "rand"), (@"bitcoins?|btc", "BTC", "bitcoin", "bitcoin"), (@"ether(?:eum)?s?|eth", "ETH", "ether", "ether"),
    ];

    /// <summary>All names, for a pattern.</summary>
    public static readonly string Any = string.Join("|", All.Select(c => c.Rx));

    public static string? Code(string name) => All.FirstOrDefault(c => Regex.IsMatch(name.Trim(), $"^(?:{c.Rx})$", RegexOptions.IgnoreCase)).Code;

    public static string Here { get { try { return new RegionInfo(CultureInfo.CurrentCulture.Name).ISOCurrencySymbol; } catch (ArgumentException) { return RegionInfo.CurrentRegion.ISOCurrencySymbol; } } }

    /// <summary>"9,278 rupees", "1 dollar", "0.93 euros". India writes 92,78,000.</summary>
    public static string Say(double n, string code)
    {
        var c = All.FirstOrDefault(x => x.Code == code);
        int digits = Math.Abs(n) >= 1000 ? 0 : Math.Abs(n) >= 0.1 ? 2 : 6;
        double v = Math.Round(n, digits);
        string number = v == Math.Floor(v) ? v.ToString("#,0", Style(code)) : v.ToString(digits == 2 ? "#,0.00" : "#,0.######", Style(code));
        return $"{number} {(c.Code is null ? code : v == 1 ? c.One : c.Many)}";
    }

    static CultureInfo Style(string code) => code is "INR" or "PKR" or "NPR" or "LKR" or "BDT" ? Indian : CultureInfo.InvariantCulture;
    static readonly CultureInfo Indian = MakeIndian();
    static CultureInfo MakeIndian()
    {
        var c = (CultureInfo)CultureInfo.InvariantCulture.Clone();
        c.NumberFormat.NumberGroupSizes = [3, 2];
        return c;
    }
}
