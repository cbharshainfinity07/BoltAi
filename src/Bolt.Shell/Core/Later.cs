using System.Globalization;
using System.Text.RegularExpressions;
using Bolt.Shell.Tools;

namespace Bolt.Shell.Core;

/// <summary>
/// Things for later, without the AI: "shut down in 10 minutes", "stop the music in half an hour", "remind me to drink water every hour".
/// They become a Bolt Watch, like the alarms. Restart, sleep and shut down still ask when set, and count down before they happen.
/// </summary>
public static class Later
{
    static Regex Rx(string p) => new(p, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    const string When = @"(?<when>(?:in|after) (?:\d{1,3}|an?|half)\b[a-z0-9 ]*|(?:(?:today|tomorrow|tonight) )?at (?:\d|noon|midnight|half|quarter).*)";

    /// <summary>The request, already cleaned and with its numbers in digits; null when it isn't for later.</summary>
    public static ToolCall? For(string s, DateTime now)
    {
        if ((Every(s, now) ?? Dated(s, now)) is { } every) return every;
        if (Rx(@"^(?:stop|quit) reminding me (?:to|about|that) (?<x>.+)$").Match(s) is { Success: true } stop) return new ToolCall("remove_watch", ("which", stop.Groups["x"].Value));
        var m = Rx($@"^(?<do>[a-z].+?),? {When}$").Match(s);
        if (!m.Success) m = Rx($@"^{When.Replace("[a-z0-9 ]*", "[a-z0-9 ]*?").Replace(".*)", ".*?)")},? (?:please )?(?<do>(?:shut|turn|switch|power|restart|reboot|put|lock|sleep|pause|stop|mute|unmute)\b.*)$").Match(s);
        if (!m.Success || What(m.Groups["do"].Value) is not { } what) return null;
        string when = Rx("^after ").Replace(m.Groups["when"].Value, "in ");
        if (OwnRequests.For($"remind me {when} to x", now) is not { Name: "add_watch" } r || r.Arg("say") is not ("x" or "X")) return null;
        var args = new List<(string, string)> { ("when", "time"), ("at", r.Arg("at")), ("do", what) };
        if (r.Arg("on").Length > 0) args.Add(("on", r.Arg("on")));
        return new ToolCall("add_watch", [.. args]);
    }

    /// <summary>The commands that make sense later, in the words they're run with when the time comes.</summary>
    static string? What(string command)
    {
        var i = VoiceCommands.Parse(command);
        return i.Kind switch
        {
            VoiceIntentKind.OpenApp when !Rx(@"\b(at|in|on)\b").IsMatch(i.Arg) => $"open {i.Arg}",
            VoiceIntentKind.Pause => "pause the music",
            VoiceIntentKind.Mute => "mute",
            VoiceIntentKind.Unmute => "unmute",
            VoiceIntentKind.DndOn => "turn on do not disturb",
            VoiceIntentKind.DndOff => "turn off do not disturb",
            VoiceIntentKind.Tool => i.Call?.Name switch
            {
                "shut_down_pc" => "shut down the PC",
                "restart_pc" => "restart the PC",
                "sleep_pc" => "put the PC to sleep",
                "lock_pc" => "lock the PC",
                "set_radio" or "set_theme" or "set_brightness" => command,
                _ => null,
            },
            _ => null,
        };
    }

    /// <summary>"Remind me to drink water every hour", "every 30 minutes remind me to stretch".</summary>
    static ToolCall? Every(string s, DateTime now)
    {
        const string every = @"every (?:(?<n>\d{1,3}) (?<u>minutes?|mins?|hours?)|(?<half>half(?: an)? hour|half-hour)|(?<other>other|second) hour|(?<hour>(?:single )?hour))";
        var m = Rx($@"^remind me {every} (?:to|that|about) (?<what>.+)$").Match(s);
        if (!m.Success) m = Rx($@"^remind me (?:to|that|about) (?<what>.+?),? {every}$").Match(s);
        if (!m.Success) m = Rx($@"^{every},? remind me (?:to|that|about) (?<what>.+)$").Match(s);
        if (!m.Success || Rx(@"\b(until|till|from|between|except|unless|if|when|starting)\b").IsMatch(m.Groups["what"].Value)) return null;
        int min = m.Groups["half"].Success ? 30 : m.Groups["other"].Success ? 120 : m.Groups["hour"].Success ? 60
            : int.Parse(m.Groups["n"].Value) * (m.Groups["u"].Value.StartsWith('h') ? 60 : 1);
        if (min is < 5 or > 12 * 60) return null;
        string what = m.Groups["what"].Value.Trim(' ', ',', '.');
        return new ToolCall("add_watch", ("when", "time"), ("at", now.AddMinutes(min).ToString("HH:mm", CultureInfo.InvariantCulture)),
            ("say", OwnRequests.You(what)), ("repeat", "true"), ("on", $"every {min} min"));
    }

    const string Months = "january|february|march|april|may|june|july|august|september|october|november|december";

    /// <summary>"Remind me to pay the rent on the 1st of every month", "remind me every year on 14 March about mom's birthday". Without a time: 9 in the morning.</summary>
    static ToolCall? Dated(string s, DateTime now)
    {
        const string day = @"(?:the )?(?<d>\d{1,2})(?:st|nd|rd|th)?";
        const string date = $@"(?:{day}(?: of)? (?<m>{Months})|(?<m>{Months}) {day})";
        const string often = $@"(?:(?:on )?{day} (?:of )?(?:every|each) month|(?:every|each) month on {day}|every (?<d>\d{{1,2}})(?:st|nd|rd|th)(?: of the month)?|(?:every|each) year on {date}|(?:on )?{date} (?:every|each) year)";
        const string at = @"(?: at (?<t>[a-z0-9: ]+?))?";
        var m = Rx($@"^remind me (?:to|that|about|of) (?<what>.+?),? {often}{at}$").Match(s);
        if (!m.Success) m = Rx($@"^remind me {often}{at} (?:to|that|about|of) (?<what>.+)$").Match(s);
        if (!m.Success) m = Rx($@"^{often}{at},? remind me (?:to|that|about|of) (?<what>.+)$").Match(s);
        if (!m.Success || !int.TryParse(m.Groups["d"].Value, out int d) || d is < 1 or > 31) return null;
        string on;
        if (m.Groups["m"].Success)
        {
            int month = Array.IndexOf(Months.Split('|'), m.Groups["m"].Value.ToLowerInvariant()) + 1;
            if (d > DateTime.DaysInMonth(2024, month)) return null;
            on = $"year {month:00}-{d:00}";
        }
        else on = $"month {d}";
        string time = "09:00";
        if (m.Groups["t"].Success)
        {
            if (OwnRequests.For($"remind me at {m.Groups["t"].Value} to x", now) is not { Name: "add_watch" } r || r.Arg("say") is not ("x" or "X")) return null;
            time = r.Arg("at");
        }
        return new ToolCall("add_watch", ("when", "time"), ("at", time), ("say", OwnRequests.You(m.Groups["what"].Value.Trim(' ', ',', '.'))), ("repeat", "true"), ("on", on));
    }

    // ------------------------------------------------------------------ birthdays

    /// <summary>"How old am I", "how long until my birthday", from a birthday the user told Bolt. Null when the question is another one.</summary>
    public static string? Birthday(string s, Func<string?> birthday, DateTime today)
    {
        bool age = Rx(@"^how old (?:am i|will i be(?: (?:this year|next|on my (?:next )?birthday))?|i am)$").IsMatch(s);
        bool wait = Rx(@"^(?:how (?:long|many days)(?: is it| are there| left)? (?:until|till|til|to|before) my(?: next)? birthday|when(?:'s| is) my(?: next)? birthday)$").IsMatch(s);
        if (!age && !wait) return null;
        if (birthday() is not { Length: > 0 } told) return "Tell me your birthday first, like: remember my birthday is 14 March 2003";
        if (Date(told) is not { } d) return wait ? $"Your birthday is {told}" : null;
        var next = On(d.Day, d.Month, today.Year) is var here && here >= today.Date ? here : On(d.Day, d.Month, today.Year + 1);
        int days = (next - today.Date).Days;
        if (age)
        {
            if (!d.HasYear) return "You told me the day, not the year. Say: remember my birthday is 14 March 2003";
            int turns = next.Year - d.Year, old = days == 0 ? turns : turns - 1;
            if (s.Contains("will i be")) return $"You turn {(days == 0 ? turns : turns)} on {next:d MMMM}";
            return days == 0 ? $"You're {old} today, happy birthday" : $"You're {old}, and turn {turns} on {next:d MMMM}";
        }
        return days == 0 ? "It's today, happy birthday" : $"Your birthday is on {next:dddd d MMMM}, {(days == 1 ? "tomorrow" : $"{days} days from now")}";
    }

    static DateTime On(int day, int month, int year) => new(year, month, Math.Min(day, DateTime.DaysInMonth(year, month)));

    readonly record struct Told(int Day, int Month, int Year, bool HasYear);

    /// <summary>"14 March 2003", "March 14th", "14/3/2003" where only one reading is possible.</summary>
    static Told? Date(string s)
    {
        s = Rx(@"\b(\d{1,2})(?:st|nd|rd|th)\b").Replace(s.Trim().TrimEnd('.'), "$1").Replace(",", " ").Replace(" of ", " ");
        s = Rx(@"\s+").Replace(s, " ");
        var en = CultureInfo.GetCultureInfo("en-GB");
        foreach (var f in new[] { "d MMMM yyyy", "d MMM yyyy", "MMMM d yyyy", "MMM d yyyy", "yyyy-MM-dd" })
            if (DateTime.TryParseExact(s, f, en, DateTimeStyles.None, out var full) && full.Year is > 1900 and < 2100) return new(full.Day, full.Month, full.Year, true);
        foreach (var f in new[] { "d MMMM yyyy", "d MMM yyyy", "MMMM d yyyy", "MMM d yyyy" })
            if (DateTime.TryParseExact(s + " 2024", f, en, DateTimeStyles.None, out var day)) return new(day.Day, day.Month, 0, false);      // a leap year: 29 February is a birthday too
        if (Rx(@"^(\d{1,2})[/.-](\d{1,2})[/.-](\d{4})$").Match(s) is { Success: true } n)
        {
            int a = int.Parse(n.Groups[1].Value), b = int.Parse(n.Groups[2].Value), y = int.Parse(n.Groups[3].Value);
            if (a > 12 && a <= 31 && b is >= 1 and <= 12) return new(a, b, y, true);
            if (b > 12 && b <= 31 && a is >= 1 and <= 12) return new(b, a, y, true);
            if (a == b && a >= 1) return new(a, b, y, true);
        }
        return null;
    }
}
