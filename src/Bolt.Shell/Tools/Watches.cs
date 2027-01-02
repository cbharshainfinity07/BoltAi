using System.Collections.Concurrent;
using System.IO;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Windows.Threading;
using Bolt.Shell.Core;
using Bolt.Shell.Sense;
using Serilog;
using Windows.Networking.Connectivity;
using Windows.System.Power;

namespace Bolt.Shell.Tools;

/// <summary>
/// One "tell me when …" / "when … do …". The AI turns the sentence into this once; after that the watching runs here
/// with Windows events: no AI, no internet, no tokens. Say = what to tell the user (empty: a sentence made from the
/// event); Do = a command to run as if spoken; FileAction (move/copy/open + To) = what to do with a new file.
/// Approved = the user already said yes to the risky part (shut down, restart, sleep) when the watch was made.
/// </summary>
public sealed record Watch(
    string Id, string Spoken, string When,
    string App = "", string From = "", string Contains = "", int Percent = 0, string Folder = "", string Kind = "", string At = "",
    string Say = "", string Do = "", string FileAction = "", string To = "",
    bool Repeat = false, bool Approved = false, DateTime Created = default, DateTime? LastFired = null, int Fired = 0,
    string On = "")      // time: "2026-12-28" = that day; "mon,thu" = on those days; "every 60 min" = again and again; "month 5" = on the 5th; "year 03-14" = on 14 March; empty = the next time the clock shows At
{
    /// <summary>"Priya on WhatsApp", "battery at 20%": short, for lists and the island.</summary>
    public string Short => When switch
    {
        "notification" => (From.Length > 0 ? From : Contains.Length > 0 ? $"“{Contains}”" : "a notification") + (App.Length > 0 ? $" on {App}" : ""),
        "download" => Contains.Length > 0 ? $"download of {Contains}" : "a download to finish",
        "battery_below" => $"battery at {Percent}%",
        "battery_above" => $"battery charged to {Percent}%",
        "charger_in" => "charger plugged in",
        "charger_out" => "charger unplugged",
        "app_open" => $"{App} opening",
        "app_close" => $"{App} closing",
        "new_file" => $"new {(Kind.Length > 0 ? Kind + " " : "")}files in {Watches.FolderLabel(Folder)}",
        "time" => Watches.Every(On) is { } min ? Watches.SayEvery(min) : $"{Watches.SayTime(At)}{Watches.SayDay(On, Repeat, DateTime.Now)}",
        "online" => "the internet coming back",
        "offline" => "the internet going down",
        "back" => "you coming back to this PC",
        _ => When,
    };
}

/// <summary>Bolt Watch: stores the watches (encrypted, like memory) and listens for the events they need.</summary>
public static class Watches
{
    public const int Max = 20;
    public static readonly string[] Kinds =
        ["notification", "download", "battery_below", "battery_above", "charger_in", "charger_out", "app_open", "app_close", "new_file", "time", "online", "offline", "back"];

    static readonly byte[] Salt = "Bolt.Watches.v1"u8.ToArray();
    static readonly object Gate = new();
    static List<Watch>? _list;
    static string FilePath => Path.Combine(SettingsStore.DataDir, "watches.dat");

    /// <summary>A watch's moment came: the watch and what happened ("Priya on WhatsApp: are you free?"). Raised on the UI thread.</summary>
    public static event Action<Watch, string, string>? Fired;   // watch, what happened, the file (new_file / download) or ""
    public static event Action? Changed;

    static Dispatcher? _ui;

    // ------------------------------------------------------------------ store

    public static IReadOnlyList<Watch> All() { lock (Gate) return [.. Load()]; }

    static List<Watch> Load()
    {
        if (_list is not null) return _list;
        try
        {
            if (File.Exists(FilePath))
                _list = [.. (JsonSerializer.Deserialize<List<Watch?>>(Encoding.UTF8.GetString(
                    ProtectedData.Unprotect(File.ReadAllBytes(FilePath), Salt, DataProtectionScope.CurrentUser))) ?? []).OfType<Watch>().Where(w => w.Id is not null && w.When is not null)];
        }
        catch (Exception ex) { Log.Warning("Watch: can't read watches.dat ({Err}) — starting empty", ex.GetType().Name); SafeFile.PutAside(FilePath); }
        return _list ??= [];
    }

    static void Save()
    {
        try { SafeFile.Write(FilePath, ProtectedData.Protect(Encoding.UTF8.GetBytes(JsonSerializer.Serialize(_list)), Salt, DataProtectionScope.CurrentUser)); }
        catch (Exception ex) { Log.Warning(ex, "Watch: couldn't save"); }
    }

    public static (bool Ok, string Why) Add(Watch w)
    {
        lock (Gate)
        {
            var l = Load();
            if (l.Count >= Max) return (false, $"Bolt keeps at most {Max} watches — remove one first");
            if (l.Any(x => x with { Id = "", Created = default, Spoken = "" } == w with { Id = "", Created = default, Spoken = "" }))
                return (false, "I'm already watching for that");
            l.Add(w);
            Save();
        }
        Log.Information("Watch: added {Id} — {When} ({Short}){Repeat}", w.Id, w.When, w.Short, w.Repeat ? ", every time" : "");
        Rearm();
        return (true, "");
    }

    public static Watch? Remove(string id)
    {
        Watch? w;
        lock (Gate)
        {
            var l = Load();
            w = l.FirstOrDefault(x => x.Id == id);
            if (w is null) return null;
            l.Remove(w);
            Save();
        }
        Log.Information("Watch: removed {Id} ({Short})", w.Id, w.Short);
        Rearm();
        return w;
    }

    public static int RemoveAll()
    {
        int n;
        lock (Gate) { n = Load().Count; _list = []; Save(); }
        Log.Information("Watch: removed all ({N})", n);
        Rearm();
        return n;
    }

    /// <summary>The watches whose description matches what was said ("priya", "battery", "the download").</summary>
    public static List<Watch> Matching(string words)
    {
        var ws = Regex.Matches(words.ToLowerInvariant(), @"[\p{L}\p{N}]+").Select(m => m.Value)
            .Where(x => x is not ("the" or "for" or "my" or "a" or "watch" or "watching" or "when" or "about" or "of" or "to" or "on" or "in")).ToList();
        if (ws.Count == 0) return [];
        return All().Where(w =>
        {
            string text = $"{w.Short} {w.Spoken} {w.App} {w.From} {w.Contains} {w.Kind} {w.When.Replace('_', ' ')}".ToLowerInvariant();
            return ws.All(x => text.Contains(x) || (x.EndsWith('s') && text.Contains(x[..^1])));
        }).ToList();
    }

    // ------------------------------------------------------------------ listening

    /// <summary>Call once on the UI thread: listeners start only for the kinds of watch that exist.</summary>
    public static void Start(Dispatcher ui)
    {
        _ui = ui;
        NotifySense.Arrived += OnNotification;   // free: only runs when a notification arrives anyway
        DownloadSense.Finished += OnDownload;
        Rearm();
        Log.Information("Watch: {N} watch(es) loaded", All().Count);
    }

    static bool _power, _net;
    static int _pct = -1;
    static bool _plugged;
    static readonly Dictionary<string, FileSystemWatcher> Folders = new(StringComparer.OrdinalIgnoreCase);
    static DispatcherTimer? _timeTimer, _appCheck, _backCheck;
    static bool _wakes;
    static IntPtr _fgHook;
    static WinEventProc? _fgProc;
    static readonly Dictionary<string, bool> AppOpen = new(StringComparer.OrdinalIgnoreCase);
    static bool? _online;
    static Debouncer? _netDebounce;

    /// <summary>Starts the listeners the current watches need and stops the rest (called after every change).</summary>
    public static void Rearm()
    {
        if (_ui is null) return;
        if (!_ui.CheckAccess()) { _ui.BeginInvoke(Rearm); return; }
        var all = All();
        bool Has(params string[] kinds) => all.Any(w => kinds.Contains(w.When));

        // battery and charger: Windows' power events
        if (Has("battery_below", "battery_above", "charger_in", "charger_out") != _power)
        {
            _power = !_power;
            if (_power)
            {
                _pct = PowerManager.RemainingChargePercent; _plugged = PowerManager.PowerSupplyStatus != PowerSupplyStatus.NotPresent;
                PowerManager.RemainingChargePercentChanged += OnPower; PowerManager.PowerSupplyStatusChanged += OnPower;
            }
            else { PowerManager.RemainingChargePercentChanged -= OnPower; PowerManager.PowerSupplyStatusChanged -= OnPower; }
        }

        // internet: the network status event (bursts are coalesced)
        if (Has("online", "offline") != _net)
        {
            _net = !_net;
            if (_net) { _online = Online(); _netDebounce = new Debouncer(TimeSpan.FromSeconds(3), OnNetwork); NetworkInformation.NetworkStatusChanged += OnNetStatus; }
            else { NetworkInformation.NetworkStatusChanged -= OnNetStatus; _netDebounce?.Dispose(); _netDebounce = null; }
        }

        // new files: one FileSystemWatcher per watched folder
        var dirs = all.Where(w => w.When == "new_file").Select(w => FolderPath(w.Folder)).Where(d => d is not null).Select(d => d!).ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (var d in Folders.Keys.Except(dirs).ToList()) { Folders[d].Dispose(); Folders.Remove(d); }
        foreach (var d in dirs.Where(d => !Folders.ContainsKey(d) && Directory.Exists(d)))
        {
            var fw = new FileSystemWatcher(d) { IncludeSubdirectories = false, NotifyFilter = NotifyFilters.FileName };
            fw.Created += (_, e) => OnNewFile(d, e.FullPath);
            fw.Renamed += (_, e) => OnNewFile(d, e.FullPath);   // browsers rename "x.crdownload" to "x.pdf"
            fw.EnableRaisingEvents = true;
            Folders[d] = fw;
        }

        // the user coming back: asked every 5 s, only while such a watch exists
        if (Has("back") != (_backCheck is not null))
        {
            _backCheck?.Stop();
            _backCheck = null;
            if (Has("back"))
            {
                var user = new UserAway();
                _backCheck = new DispatcherTimer(TimeSpan.FromSeconds(5), DispatcherPriority.Background, (_, _) =>
                {
                    if (!user.Returned(DateTime.Now, UserAway.Idle(), LockedPc.Now)) return;
                    foreach (var w in All().Where(w => w.When == "back")) Fire(w, "Welcome back");
                }, _ui);
                _backCheck.Start();
            }
        }

        // apps opening and closing: the foreground-window event (closing a window always changes it), plus a light
        // check every 15 s for apps closed in the background — only while an app watch exists
        bool apps = Has("app_open", "app_close");
        if (apps && _fgHook == IntPtr.Zero)
        {
            _fgProc = (_, _, _, _, _, _, _) => _ui.BeginInvoke(CheckApps);
            _fgHook = SetWinEventHook(EVENT_SYSTEM_FOREGROUND, EVENT_SYSTEM_FOREGROUND, IntPtr.Zero, _fgProc, 0, 0, WINEVENT_OUTOFCONTEXT);
            _appCheck = new DispatcherTimer(TimeSpan.FromSeconds(15), DispatcherPriority.Background, (_, _) => CheckApps(), _ui);
            _appCheck.Start();
        }
        else if (!apps && _fgHook != IntPtr.Zero)
        {
            UnhookWinEvent(_fgHook); _fgHook = IntPtr.Zero; _fgProc = null;
            _appCheck?.Stop(); _appCheck = null;
        }
        foreach (var a in AppOpen.Keys.Except(all.Where(w => w.When is "app_open" or "app_close").Select(w => w.App), StringComparer.OrdinalIgnoreCase).ToList()) AppOpen.Remove(a);
        foreach (var w in all.Where(w => w.When is "app_open" or "app_close" && !AppOpen.ContainsKey(w.App))) AppOpen[w.App] = IsOpen(w.App);

        // times: one timer set to the next one due
        _timeTimer?.Stop();
        var next = all.Where(w => w.When == "time").Select(w => (w, at: NextTime(w))).Where(x => x.at is not null).OrderBy(x => x.at).FirstOrDefault();
        if (next.w is not null)
        {
            var wait = next.at!.Value - DateTime.Now;
            _timeTimer ??= new DispatcherTimer(DispatcherPriority.Normal, _ui);
            _timeTimer.Tick -= OnTimeTick; _timeTimer.Tick += OnTimeTick;
            // long waits are re-checked hourly (the PC may sleep; the clock may change)
            _timeTimer.Interval = wait <= TimeSpan.Zero ? TimeSpan.FromMilliseconds(200) : wait > TimeSpan.FromHours(1) ? TimeSpan.FromHours(1) : wait;
            _timeTimer.Start();
        }
        if (!_wakes) { _wakes = true; WakeTimer.Due += () => _ui?.BeginInvoke(Rearm); }                  // after a sleep the timer above may be late
        WakeTimer.Set(all.Where(w => w.When == "time" && WatchTools.IsAlarm(w)).Min(NextTime));          // alarms only: a reminder can wait for the user
        Changed?.Invoke();
    }

    // ------------------------------------------------------------------ events → watches

    static void OnNotification(NotifyItem n)
    {
        foreach (var w in All().Where(w => w.When == "notification"))
        {
            if (w.App.Length > 0 && !Like(n.App, w.App)) continue;
            if (w.From.Length > 0 && !Like(n.Title, w.From)) continue;
            if (w.Contains.Length > 0 && !Like($"{n.Title} {(n.Hidden ? "" : n.Body)}", w.Contains)) continue;
            string body = n.Hidden ? " (preview hidden)" : n.Body.Length > 0 ? $": {Clip(n.Body, 90)}" : "";
            Fire(w, $"{n.Title}{(Like(n.Title, n.App) ? "" : $" on {n.App}")}{body}");
        }
    }

    static void OnDownload(string path)
    {
        string name = Path.GetFileName(path);
        foreach (var w in All().Where(w => w.When == "download"))
        {
            if (w.Contains.Length > 0 && !Like(name, w.Contains)) continue;
            if (w.Kind.Length > 0 && !OfKind(path, w.Kind)) continue;
            Fire(w, $"Downloaded {name}", path);
        }
    }

    static readonly ConcurrentDictionary<string, DateTime> SeenFiles = new(StringComparer.OrdinalIgnoreCase);

    static void OnNewFile(string dir, string path)
    {
        string name = Path.GetFileName(path);
        if (name.StartsWith("~$") || name.StartsWith('.') || Regex.IsMatch(name, @"\.(crdownload|part|partial|tmp|download|opdownload)$", RegexOptions.IgnoreCase)) return;
        if (SeenFiles.TryGetValue(path, out var t) && (DateTime.UtcNow - t).TotalSeconds < 30) return;
        SeenFiles[path] = DateTime.UtcNow;
        _ = Task.Run(async () =>
        {
            // wait until it's complete (a copy or download still being written can't be opened)
            for (int i = 0; i < 30; i++)
            {
                await Task.Delay(1000);
                if (!File.Exists(path) && !Directory.Exists(path)) return;
                if (Directory.Exists(path) || DownloadSense_CanRead(path)) break;
            }
            _ui?.BeginInvoke(() =>
            {
                foreach (var w in All().Where(w => w.When == "new_file" && string.Equals(FolderPath(w.Folder), dir, StringComparison.OrdinalIgnoreCase)))
                {
                    if (w.Kind.Length > 0 && !OfKind(path, w.Kind)) continue;
                    if (w.Contains.Length > 0 && !Like(name, w.Contains)) continue;
                    Fire(w, $"New in {FolderLabel(w.Folder)}: {name}", path);
                }
            });
        });
    }

    static bool DownloadSense_CanRead(string path)
    {
        try { using var f = File.Open(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite); return f.Length > 0; } catch { return false; }
    }

    static void OnPower(object? sender, object e) => _ui?.BeginInvoke(() =>
    {
        int pct = PowerManager.RemainingChargePercent;
        bool plugged = PowerManager.PowerSupplyStatus != PowerSupplyStatus.NotPresent;
        int was = _pct; bool wasPlugged = _plugged;
        _pct = pct; _plugged = plugged;
        foreach (var w in All())
        {
            switch (w.When)
            {
                case "battery_below" when !plugged && pct <= w.Percent && (was > w.Percent || wasPlugged): Fire(w, $"Battery is at {pct}%"); break;
                case "battery_above" when pct >= w.Percent && was < w.Percent: Fire(w, $"Battery is charged to {pct}%"); break;
                case "charger_in" when plugged && !wasPlugged: Fire(w, $"Charger plugged in · battery {pct}%"); break;
                case "charger_out" when !plugged && wasPlugged: Fire(w, $"Charger unplugged · battery {pct}%"); break;
            }
        }
    });

    static void OnNetStatus(object? sender) => _netDebounce?.Kick();

    static void OnNetwork() => _ui?.BeginInvoke(() =>
    {
        bool now = Online();
        if (_online == now) return;
        _online = now;
        foreach (var w in All().Where(w => w.When == (now ? "online" : "offline")))
            Fire(w, now ? "The internet is back" : "The internet is down");
    });

    static bool Online()
    {
        try { return NetworkInformation.GetInternetConnectionProfile()?.GetNetworkConnectivityLevel() == NetworkConnectivityLevel.InternetAccess; }
        catch { return false; }
    }

    static void CheckApps()
    {
        foreach (var app in AppOpen.Keys.ToList())
        {
            bool open = IsOpen(app), was = AppOpen[app];
            if (open == was) continue;
            AppOpen[app] = open;
            Log.Information("Watch: {App} {State}", app, open ? "opened" : "closed");
            foreach (var w in All().Where(w => w.When == (open ? "app_open" : "app_close") && string.Equals(w.App, app, StringComparison.OrdinalIgnoreCase)))
                Fire(w, $"{Title(app)} {(open ? "opened" : "closed")}");
        }
    }

    static bool IsOpen(string app) => WindowTools.Find(app, titles: false) is not null;

    static void OnTimeTick(object? sender, EventArgs e)
    {
        _timeTimer?.Stop();
        var now = DateTime.Now;
        foreach (var w in All().Where(w => w.When == "time"))
            if (NextTime(w) is { } at && at <= now.AddSeconds(1))
                Fire(w, Every(w.On) is not null ? $"It's {now:h:mm tt}" : now - at > TimeSpan.FromMinutes(10) ? $"This was for {SayTime(w.At)}{(at.Date == now.Date ? "" : $" on {at:dddd d MMMM}")}, but the PC was off or asleep" : $"It's {SayTime(w.At)}");
        Rearm();
    }

    public static DateTime? Day(string on) =>
        DateTime.TryParseExact(on, "yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.None, out var d) ? d : null;

    /// <summary>"every 60 min" → 60.</summary>
    public static int? Every(string on) => Regex.Match(on, @"^every (\d{1,3}) min$") is { Success: true } m && int.Parse(m.Groups[1].Value) is >= 5 and <= 720 and var n ? n : null;

    /// <summary>"month 5" → the 5th of every month; "year 03-14" → every 14 March.</summary>
    public static (int Day, int? Month)? Dated(string on)
    {
        if (Regex.Match(on, @"^month (\d{1,2})$") is { Success: true } m && int.Parse(m.Groups[1].Value) is >= 1 and <= 31 and var d) return (d, null);
        return DateTime.TryParseExact("2024-" + (on.StartsWith("year ") ? on[5..] : ""), "yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.None, out var y) ? (y.Day, y.Month) : null;
    }

    public static string SayEvery(int min) => min == 60 ? "every hour" : min % 60 == 0 ? $"every {min / 60} hours" : min == 90 ? "every hour and a half" : $"every {min} minutes";

    /// <summary>"mon,thu" → Monday and Thursday.</summary>
    public static HashSet<DayOfWeek> Days(string on) =>
        Day(on) is not null ? [] : [.. Enum.GetValues<DayOfWeek>().Where(d => Regex.IsMatch(on, $@"\b{d.ToString()[..3]}", RegexOptions.IgnoreCase))];

    /// <summary>" tomorrow", " on Friday", " on Friday 8 January", " every Monday and Thursday"; empty when it's simply the next time.</summary>
    public static string SayDay(string on, bool repeat, DateTime now)
    {
        if (Day(on) is { } d)
        {
            int ahead = (d - now.Date).Days;
            return ahead switch { 0 => " today", 1 => " tomorrow", > 1 and < 7 => $" on {d:dddd}", _ => $" on {d:dddd d MMMM}{(d.Year == now.Year || ahead is > 0 and < 60 ? "" : $" {d.Year}")}" };
        }
        if (Dated(on) is { } dated)
            return dated.Month is { } month ? $" every year on {new DateTime(2024, month, dated.Day):d MMMM}"
                : $" on the {dated.Day}{(dated.Day is 11 or 12 or 13 ? "th" : (dated.Day % 10) switch { 1 => "st", 2 => "nd", 3 => "rd", _ => "th" })} of every month";
        var days = Days(on);
        if (days.Count is 0 or 7) return repeat ? " every day" : "";
        bool weekend = days.Contains(DayOfWeek.Saturday) && days.Contains(DayOfWeek.Sunday);
        if (days.Count == 5 && !days.Contains(DayOfWeek.Saturday) && !days.Contains(DayOfWeek.Sunday)) return " on weekdays";
        if (days.Count == 2 && weekend) return " on weekends";
        var names = days.OrderBy(x => ((int)x + 6) % 7).Select(x => x.ToString()).ToList();
        return " every " + (names.Count == 1 ? names[0] : string.Join(", ", names.SkipLast(1)) + " and " + names[^1]);
    }

    /// <summary>When a time watch is next due: today at At, or tomorrow if that's gone (or it fired today already).</summary>
    public static DateTime? NextTime(Watch w)
    {
        if (Every(w.On) is { } min) return (w.LastFired is { } last && last > w.Created ? last : w.Created).AddMinutes(min);
        if (!TimeSpan.TryParse(w.At, out var t) || t < TimeSpan.Zero || t >= TimeSpan.FromDays(1)) return null;
        if (Day(w.On) is { } day) return day + t;
        if (Dated(w.On) is { } dated)
        {
            // the first one after it was made that hasn't gone off yet; one missed while the PC was off comes as soon as Bolt runs
            var since = w.LastFired is { } gone && gone > w.Created ? gone : w.Created.AddSeconds(-30);
            for (int i = 0; i <= 13; i++)
            {
                var month = new DateTime(since.Year, since.Month, 1).AddMonths(i);
                if (dated.Month is { } only && month.Month != only) continue;
                var at = month.AddDays(Math.Min(dated.Day, DateTime.DaysInMonth(month.Year, month.Month)) - 1) + t;      // "the 31st" in June: the last day
                if (at >= since) return at;
            }
            return null;
        }
        var today = DateTime.Today + t;
        if (Days(w.On) is { Count: > 0 } days)
        {
            for (int i = 0; i <= 7; i++)
            {
                var at = today.AddDays(i);
                if (days.Contains(at.DayOfWeek) && at >= w.Created.AddSeconds(-30) && !(i == 0 && w.LastFired?.Date == DateTime.Today)) return at;
            }
            return null;
        }
        bool firedToday = w.LastFired is { } f && f.Date == DateTime.Today && f.TimeOfDay >= t - TimeSpan.FromMinutes(1);
        if (firedToday) return today.AddDays(1);
        if (today < w.Created.AddSeconds(-30)) return today.AddDays(1);   // made after that time today: tomorrow
        return today;   // also a time missed while the PC slept: it fires as soon as Bolt sees it
    }

    // ------------------------------------------------------------------ firing

    static readonly ConcurrentDictionary<string, DateTime> LastFire = new();

    static void Fire(Watch w, string what, string file = "")
    {
        if (_ui is not null && !_ui.CheckAccess()) { _ui.BeginInvoke(() => Fire(w, what, file)); return; }
        // the same watch at most once every 15 s; a repeating watch at most 60 times a day (no runaway loops)
        if (LastFire.TryGetValue(w.Id, out var last) && (DateTime.UtcNow - last).TotalSeconds < 15) return;
        if (w.Repeat && w.LastFired?.Date == DateTime.Today && w.Fired >= 60) { Log.Warning("Watch: {Id} fired 60 times today — paused until tomorrow", w.Id); return; }
        LastFire[w.Id] = DateTime.UtcNow;
        lock (Gate)
        {
            var l = Load();
            int i = l.FindIndex(x => x.Id == w.Id);
            if (i < 0) return;   // removed meanwhile
            if (w.Repeat) l[i] = w with { LastFired = DateTime.Now, Fired = w.LastFired?.Date == DateTime.Today ? w.Fired + 1 : 1 };
            else l.RemoveAt(i);
            Save();
        }
        Log.Information("Watch: fired {Id} ({Short}){Once}", w.Id, w.Short, w.Repeat ? "" : " — done, removed");
        Fired?.Invoke(w, what, file);
        if (!w.Repeat) Rearm();
    }

    // ------------------------------------------------------------------ helpers

    static bool Like(string text, string want)
    {
        string t = Squash(text), x = Squash(want);
        return x.Length > 0 && t.Contains(x);
    }

    static string Squash(string s) => Regex.Replace(s.ToLowerInvariant(), @"[^\p{L}\p{N}]", "");
    static string Clip(string s, int n) => s.Length <= n ? s : s[..(n - 1)].TrimEnd() + "…";
    static string Title(string s) => s.Length == 0 ? s : char.ToUpperInvariant(s[0]) + s[1..];

    public static bool OfKind(string path, string kind)
    {
        string ext = Path.GetExtension(path).TrimStart('.').ToLowerInvariant();
        string k = kind.ToLowerInvariant().TrimStart('.').TrimEnd('s');
        return k switch
        {
            "pdf" => ext == "pdf",
            "image" or "photo" or "picture" or "screenshot" => ext is "png" or "jpg" or "jpeg" or "gif" or "webp" or "bmp" or "heic" or "tif" or "tiff",
            "video" or "movie" => ext is "mp4" or "mkv" or "mov" or "avi" or "webm" or "wmv",
            "music" or "song" or "audio" => ext is "mp3" or "wav" or "flac" or "m4a" or "aac" or "ogg",
            "document" or "doc" => ext is "pdf" or "doc" or "docx" or "txt" or "rtf" or "odt" or "xls" or "xlsx" or "ppt" or "pptx" or "csv",
            "zip" or "archive" => ext is "zip" or "rar" or "7z" or "tar" or "gz",
            "installer" or "setup" => ext is "exe" or "msi" or "msix",
            _ => ext == k,
        };
    }

    public static string? FolderPath(string folder)
    {
        if (folder.Length == 0) return KnownFolders.Downloads;
        if (Path.IsPathRooted(folder)) return folder.TrimEnd('\\');
        return KnownFolders.Find(folder) is { } k && !k.Target.StartsWith("shell:") ? k.Target : null;
    }

    public static string FolderLabel(string folder) =>
        folder.Length == 0 ? "Downloads" : Path.IsPathRooted(folder) ? Path.GetFileName(folder.TrimEnd('\\')) : KnownFolders.Find(folder)?.Label ?? folder;

    /// <summary>"17:30" → "5:30 PM".</summary>
    public static string SayTime(string at) => TimeSpan.TryParse(at, out var t) ? DateTime.Today.Add(t).ToString("h:mm tt") : at;

    delegate void WinEventProc(IntPtr hook, uint ev, IntPtr hwnd, int idObject, int idChild, uint thread, uint time);
    const uint EVENT_SYSTEM_FOREGROUND = 0x0003, WINEVENT_OUTOFCONTEXT = 0x0000;
    [DllImport("user32")] static extern IntPtr SetWinEventHook(uint min, uint max, IntPtr mod, WinEventProc proc, uint pid, uint tid, uint flags);
    [DllImport("user32")] static extern bool UnhookWinEvent(IntPtr hook);
}
