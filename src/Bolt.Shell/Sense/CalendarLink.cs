using System.Globalization;
using System.IO;
using System.Net.Http;
using System.Text;
using System.Text.RegularExpressions;
using Bolt.Shell.Core;
using Serilog;

namespace Bolt.Shell.Sense;

/// <summary>One event, at one time (a weekly meeting is many of these).</summary>
public sealed record CalendarEvent(DateTime Start, DateTime End, bool AllDay, string Subject, string Place);

/// <summary>
/// The user's own calendar by its private address: Google ("Secret address in iCal format"), Outlook ("Publish a calendar", ICS) and iCloud all have
/// one. Read only, straight from there to this PC; the address is kept encrypted (it opens the calendar for anyone who has it), never logged and never
/// sent anywhere else. Windows itself shares only calendars of the old Mail and Calendar app.
/// </summary>
public static class CalendarLink
{
    const string SecretName = "calendar-link";
    const int Biggest = 12_000_000;
    static readonly TimeSpan Fresh = TimeSpan.FromMinutes(5);
    static readonly HttpClient Http = new(new HttpClientHandler { AutomaticDecompression = System.Net.DecompressionMethods.All, MaxAutomaticRedirections = 5 }) { Timeout = TimeSpan.FromSeconds(15) };

    static readonly SemaphoreSlim One = new(1);
    static List<Ics.Event>? _events;
    static DateTime _read;
    static string? _link;

    public static event Action? Changed;

    public static bool On => Link().Length > 0;
    static string Link() => _link ??= Secrets.Load(SecretName) ?? "";

    /// <summary>What to show in Settings: only where it is, never the address.</summary>
    public static string Where => !On ? "" : new Uri(Link()).Host is var h && h.Contains("google") ? "Google Calendar" : h.Contains("outlook") || h.Contains("office") ? "Outlook" : h.Contains("icloud") ? "iCloud" : h;

    /// <summary>Checks the address by reading the calendar once, and keeps it only if that worked.</summary>
    public static async Task<(bool Ok, string Why)> Connect(string address)
    {
        address = address.Trim();
        if (address.StartsWith("webcal://", StringComparison.OrdinalIgnoreCase)) address = "https://" + address[9..];
        if (!Uri.TryCreate(address, UriKind.Absolute, out var u) || u.Scheme != "https") return (false, "That isn't a calendar address. It starts with https:// and usually ends with .ics");
        try
        {
            var events = Ics.Parse(await Download(address));
            Secrets.Save(SecretName, address);
            (_link, _events, _read) = (address, events, DateTime.UtcNow);
            Log.Information("Calendar link: connected ({Where}), {N} entries", Where, events.Count);
            Changed?.Invoke();
            return (true, $"Connected to {Where}");
        }
        catch (FormatException) { return (false, u.Host.Contains("google") ? "That's a normal web page. In Google Calendar, copy \"Secret address in iCal format\"" : "There is no calendar at that address"); }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or IOException)
        {
            Log.Warning("Calendar link: couldn't read it ({Err})", ex is HttpRequestException { StatusCode: { } code } ? (int)code : ex.GetType().Name);      // the message could hold the address
            return (false, "I couldn't read that address. Check the internet connection, and that it was copied completely");
        }
    }

    public static void Disconnect()
    {
        Secrets.Save(SecretName, null);
        (_link, _events) = ("", null);
        Log.Information("Calendar link: removed");
        Changed?.Invoke();
    }

    /// <summary>What's on between two times; null without a link, or if it can't be read now and never was.</summary>
    public static async Task<List<CalendarEvent>?> Read(DateTime from, DateTime until)
    {
        if (!On) return null;
        await One.WaitAsync();
        try
        {
            if (_events is null || DateTime.UtcNow - _read > Fresh)
            {
                try { _events = Ics.Parse(await Download(Link())); _read = DateTime.UtcNow; }
                catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or IOException or FormatException)
                {
                    Log.Warning("Calendar link: couldn't read it now ({Err})", ex is HttpRequestException { StatusCode: { } code } ? (int)code : ex.GetType().Name);
                }
            }
            return _events is null ? null : await Task.Run(() => Ics.Between(_events, from, until));
        }
        finally { One.Release(); }
    }

    static async Task<string> Download(string address)
    {
        using var res = await Http.GetAsync(address, HttpCompletionOption.ResponseHeadersRead);
        res.EnsureSuccessStatusCode();
        if (res.RequestMessage?.RequestUri?.Scheme != "https") throw new FormatException();
        await using var s = await res.Content.ReadAsStreamAsync();
        using var all = new MemoryStream();
        var part = new byte[81920];
        for (int n; (n = await s.ReadAsync(part)) > 0;)
        {
            all.Write(part, 0, n);
            if (all.Length > Biggest) throw new IOException("too big");
        }
        return Encoding.UTF8.GetString(all.GetBuffer(), 0, (int)all.Length);
    }
}

/// <summary>Reads iCalendar files (RFC 5545): the parts that Google, Outlook and iCloud write for events.</summary>
public static class Ics
{
    public sealed record Event(string Uid, DateTime Start, TimeZoneInfo? Zone, TimeSpan Length, bool AllDay, string Subject, string Place, string Rule, HashSet<DateTime> Not, DateTime? Instead, bool Cancelled);

    /// <summary>Start is in the event's own time zone, so that a weekly 9 o'clock stays at 9 when the clocks change. Zone null: wherever the user is.</summary>
    public static List<Event> Parse(string text)
    {
        if (!text.TrimStart('\uFEFF', ' ', '\r', '\n').StartsWith("BEGIN:VCALENDAR", StringComparison.OrdinalIgnoreCase)) throw new FormatException();
        var list = new List<Event>();
        List<(string Name, string Args, string Value)>? now = null;
        int inside = 0;                                        // an alarm inside an event has its own lines
        foreach (var line in Regex.Replace(text, @"\r?\n[ \t]", "").Split('\n'))
        {
            string l = line.TrimEnd('\r');
            if (l.Equals("BEGIN:VEVENT", StringComparison.OrdinalIgnoreCase)) { now = []; inside = 0; continue; }
            if (now is null) continue;
            if (l.StartsWith("BEGIN:", StringComparison.OrdinalIgnoreCase)) { inside++; continue; }
            if (l.Equals("END:VEVENT", StringComparison.OrdinalIgnoreCase)) { if (Make(now) is { } e) list.Add(e); now = null; continue; }
            if (l.StartsWith("END:", StringComparison.OrdinalIgnoreCase)) { inside--; continue; }
            if (inside > 0) continue;
            var m = Regex.Match(l, @"^([A-Za-z0-9-]+)((?:;[^:"";]+=(?:""[^""]*""|[^:"";]*))*):(.*)$");
            if (m.Success) now.Add((m.Groups[1].Value.ToUpperInvariant(), m.Groups[2].Value, m.Groups[3].Value));
        }
        return list;
    }

    static Event? Make(List<(string Name, string Args, string Value)> p)
    {
        (string Name, string Args, string Value)? Get(string n) => p.Where(x => x.Name == n).Select(x => ((string, string, string)?)x).FirstOrDefault();
        if (Get("DTSTART") is not { } s || Time(s.Args, s.Value) is not { } start) return null;
        TimeSpan length = start.AllDay ? TimeSpan.FromDays(1) : TimeSpan.Zero;
        if (Get("DTEND") is { } e && Time(e.Args, e.Value) is { } end) length = Utc(end.At, end.Zone) - Utc(start.At, start.Zone);
        else if (Get("DURATION") is { } d && Regex.Match(d.Value, @"^P(?:(\d+)W)?(?:(\d+)D)?(?:T(?:(\d+)H)?(?:(\d+)M)?(?:\d+S)?)?$") is { Success: true } dm)
            length = new TimeSpan(Int(dm, 1) * 7 + Int(dm, 2), Int(dm, 3), Int(dm, 4), 0);
        var not = p.Where(x => x.Name == "EXDATE").SelectMany(x => x.Value.Split(',').Select(v => Time(x.Args, v))).OfType<(DateTime At, TimeZoneInfo? Zone, bool AllDay)>()
            .Select(x => In(x.At, x.Zone, start.Zone)).ToHashSet();
        DateTime? instead = Get("RECURRENCE-ID") is { } r && Time(r.Args, r.Value) is { } was ? Utc(was.At, was.Zone) : null;
        return new(Get("UID")?.Value ?? "", start.At, start.Zone, length, start.AllDay, Text(Get("SUMMARY")?.Value), Text(Get("LOCATION")?.Value), Get("RRULE")?.Value ?? "", not, instead,
                   string.Equals(Get("STATUS")?.Value, "CANCELLED", StringComparison.OrdinalIgnoreCase));
    }

    static int Int(Match m, int g) => m.Groups[g].Success ? int.Parse(m.Groups[g].Value, CultureInfo.InvariantCulture) : 0;
    static string Text(string? s) => Regex.Replace(Regex.Replace(s ?? "", @"\\([nN,;\\])", m => m.Groups[1].Value is "n" or "N" ? " " : m.Groups[1].Value), @"\s+", " ").Trim();

    static (DateTime At, TimeZoneInfo? Zone, bool AllDay)? Time(string args, string v)
    {
        v = v.Trim();
        if (DateTime.TryParseExact(v, "yyyyMMdd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var day)) return (day, null, true);
        bool utc = v.EndsWith('Z');
        if (!DateTime.TryParseExact(v.TrimEnd('Z'), "yyyyMMdd'T'HHmmss", CultureInfo.InvariantCulture, DateTimeStyles.None, out var at)) return null;
        if (utc) return (at, TimeZoneInfo.Utc, false);
        var tz = Regex.Match(args, @";TZID=(?:""([^""]*)""|([^;:]*))", RegexOptions.IgnoreCase);
        return (at, tz.Success ? Zone(tz.Groups[1].Value + tz.Groups[2].Value) : null, false);
    }

    static TimeZoneInfo? Zone(string id)
    {
        id = id.Trim();
        for (; id.Length > 0; id = id.Contains('/') ? id[(id.IndexOf('/') + 1)..] : "")      // "/freeassociation.sourceforge.net/Europe/Berlin"
            if (TimeZoneInfo.TryFindSystemTimeZoneById(id, out var z)) return z;
        return null;
    }

    static DateTime Utc(DateTime at, TimeZoneInfo? zone)
    {
        zone ??= TimeZoneInfo.Local;
        at = DateTime.SpecifyKind(at, DateTimeKind.Unspecified);
        if (zone.IsInvalidTime(at)) at = at.AddHours(1);                            // the hour that is skipped in spring
        return TimeZoneInfo.ConvertTimeToUtc(at, zone);
    }

    static DateTime In(DateTime at, TimeZoneInfo? from, TimeZoneInfo? to) => ReferenceEquals(from, to) || from?.Id == to?.Id ? at : TimeZoneInfo.ConvertTimeFromUtc(Utc(at, from), to ?? TimeZoneInfo.Local);

    /// <summary>Everything that touches the time between the two (local times), in order.</summary>
    public static List<CalendarEvent> Between(List<Event> all, DateTime from, DateTime until)
    {
        var moved = all.Where(e => e.Instead is not null).Select(e => (e.Uid, e.Instead!.Value)).ToHashSet();
        var found = new List<CalendarEvent>();
        foreach (var e in all)
        {
            if (e.Cancelled) continue;
            foreach (var at in e.Rule.Length == 0 || e.Instead is not null ? [e.Start] : Repeat(e, until))
            {
                if (e.Instead is null && (e.Not.Contains(at) || e.AllDay && e.Not.Contains(at.Date) || moved.Contains((e.Uid, Utc(at, e.Zone))))) continue;
                var start = e.AllDay ? at : In(at, e.Zone, null);
                var end = start + e.Length;
                if (start < until && (end > from || e.Length == TimeSpan.Zero && start >= from)) found.Add(new(start, end, e.AllDay, e.Subject.Length == 0 ? "Something without a name" : e.Subject, e.Place));
            }
        }
        return [.. found.OrderBy(x => x.Start).ThenBy(x => x.Subject, StringComparer.CurrentCulture)];
    }

    static readonly string[] Days = ["SU", "MO", "TU", "WE", "TH", "FR", "SA"];

    /// <summary>The times of a repeating event, in its own time zone, from its first one until the day after <paramref name="until"/>.</summary>
    static IEnumerable<DateTime> Repeat(Event e, DateTime until)
    {
        var r = e.Rule.Split(';').Select(x => x.Split('=', 2)).Where(x => x.Length == 2).GroupBy(x => x[0].ToUpperInvariant()).ToDictionary(g => g.Key, g => g.First()[1].ToUpperInvariant());
        string freq = r.GetValueOrDefault("FREQ", "");
        int every = Math.Max(1, int.TryParse(r.GetValueOrDefault("INTERVAL"), out int i) ? i : 1), count = int.TryParse(r.GetValueOrDefault("COUNT"), out int c) ? c : int.MaxValue;
        var last = until.AddDays(2);
        if (r.TryGetValue("UNTIL", out var u) && Time("", u) is { } stop)
        {
            var end = stop.AllDay ? stop.At.AddDays(1).AddTicks(-1) : e.AllDay ? stop.At : In(stop.At, stop.Zone, e.Zone);
            if (end < last) last = end;
        }
        var by = r.GetValueOrDefault("BYDAY", "").Split(',', StringSplitOptions.RemoveEmptyEntries).Select(x => Regex.Match(x, @"^([+-]?\d+)?(SU|MO|TU|WE|TH|FR|SA)$")).Where(m => m.Success)
            .Select(m => (N: m.Groups[1].Success ? int.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture) : 0, Day: (DayOfWeek)Array.IndexOf(Days, m.Groups[2].Value))).ToList();
        int[] Numbers(string k) => [.. r.GetValueOrDefault(k, "").Split(',', StringSplitOptions.RemoveEmptyEntries).Select(x => int.TryParse(x, out int n) ? n : 0).Where(n => n != 0)];
        int[] monthDays = Numbers("BYMONTHDAY"), months = Numbers("BYMONTH"), place = Numbers("BYSETPOS");
        var first = e.Start;
        int weekStart = Math.Max(0, Array.IndexOf(Days, r.GetValueOrDefault("WKST", "MO")));

        IEnumerable<DateTime> InMonth(int year, int month)
        {
            int size = DateTime.DaysInMonth(year, month);
            var days = Enumerable.Range(1, size).Select(d => new DateTime(year, month, d));
            if (monthDays.Length > 0) days = days.Where(d => monthDays.Contains(d.Day) || monthDays.Contains(d.Day - size - 1));
            if (by.Count > 0) days = days.Where(d => by.Any(b => b.Day == d.DayOfWeek && (b.N == 0 || b.N == (d.Day - 1) / 7 + 1 || b.N == -((size - d.Day) / 7 + 1))));
            if (monthDays.Length == 0 && by.Count == 0) days = days.Where(d => d.Day == first.Day);
            var all = days.ToList();
            return place.Length == 0 ? all : all.Where((_, k) => place.Contains(k + 1) || place.Contains(k - all.Count));
        }

        IEnumerable<DateTime> Dates()
        {
            var day = first.Date;
            for (int k = 0; k < 40_000; k++)
            {
                IEnumerable<DateTime> now;
                DateTime at;
                switch (freq)
                {
                    case "DAILY":
                        at = day.AddDays((long)k * every);
                        now = (by.Count == 0 || by.Any(b => b.Day == at.DayOfWeek)) && (months.Length == 0 || months.Contains(at.Month)) ? [at] : [];
                        break;
                    case "WEEKLY":
                        at = day.AddDays(-(((int)day.DayOfWeek - weekStart + 7) % 7) + (long)k * every * 7);
                        var week = at;
                        now = by.Count == 0 ? [day.AddDays((long)k * every * 7)] : Enumerable.Range(0, 7).Select(d => week.AddDays(d)).Where(d => by.Any(b => b.Day == d.DayOfWeek));
                        break;
                    case "MONTHLY":
                        at = new DateTime(day.Year, day.Month, 1).AddMonths(k * every);
                        now = months.Length > 0 && !months.Contains(at.Month) ? [] : InMonth(at.Year, at.Month);
                        break;
                    case "YEARLY":
                        at = new DateTime(day.Year + k * every, 1, 1);
                        int year = at.Year;
                        now = (months.Length > 0 ? months.Where(m => m is >= 1 and <= 12).Order() : new[] { day.Month }.AsEnumerable()).SelectMany(m => InMonth(year, m));
                        break;
                    default: yield return day; yield break;
                }
                if (at > last) yield break;
                foreach (var d in now) if (d >= day) yield return d;
            }
        }

        int n = 0;
        foreach (var d in Dates())
        {
            var at = d + first.TimeOfDay;
            if (at > last || n++ >= count) yield break;
            yield return at;
        }
    }
}
