using System.Globalization;
using System.Text.RegularExpressions;
using Bolt.Shell.Tools;

namespace Bolt.Shell.Core;

/// <summary>
/// Alarms, reminders, weather and clocks understood without the AI: at once, without a key, and without using up the free AI limit.
/// Before 2026-12-23 even "set an alarm for 6 am" needed the AI. Only when the whole sentence fits; anything else goes on to the AI.
/// </summary>
public static class OwnRequests
{
    static Regex Rx(string p) => new(p, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    public static ToolCall? For(string raw, DateTime now)
    {
        string s = Rx(@"^\W*((hey|hi|okay|ok) )?(bolt\W+)?((please|so|and|can you|could you|will you|would you|bolt)\W+)*").Replace(raw.Replace('’', '\'').Trim(), "");
        s = Rx(@"[\s,.!?]*(\b(please|for me|thanks|thank you|bolt)[\s,.!?]*)*$").Replace(s, "");
        s = Rx(@"\b([ap])\.? ?m\b\.?").Replace(s, "$1m");
        s = OwnAnswers.Digits(s);
        return Reminder(s, now) ?? Weather(s) ?? Clock(s);
    }

    // ------------------------------------------------------------------ alarms and reminders

    const string Part = @"(?: (?:in the )?(morning|afternoon|evening)| (?:at )?(night)| (tonight|today))?";
    const string Clocked = @"(?:(half past|quarter past|quarter to) )?(\d{1,2})(?:(?::|\.| )([0-5]\d))?(?: ?(am|pm))?(?: ?o'?clock)?(?: ?(am|pm))?";
    /// <summary>"6 am", "tomorrow at 7:30", "half past 5 in the evening", "noon", "in 20 minutes".</summary>
    const string When = @"(?:in (?:(?<n>\d{1,3}|an?|half an) (?<unit>minutes?|mins?|hours?)(?<half> and a half)?)(?: from now)?" +
                        @"|(?:(?<day>tomorrow|today|tonight)(?: (?<dp>morning|afternoon|evening|night))? )?(?:(?:at|for|by|around) )?(?:(?<word>noon|midday|midnight)|" + "(?<clock>" + Clocked + ")" + @"(?<part>(?: (?:in the |this |at )?(?:morning|afternoon|evening|night|tonight|today))?))(?<day2> tomorrow(?: (?<dp2>morning|afternoon|evening|night))?)?)";

    static ToolCall? Reminder(string s, DateTime now)
    {
        string daily = @"(?<daily>(?:every ?day|daily|every (?:morning|evening|night)) )?(?:(?:at|for) )?";
        Match m;
        bool wake = false, alarm = true;
        string about = "";
        if ((m = Rx($@"^wake me(?: up)? {daily}{When}(?<daily2> every ?day| daily| every morning)?$").Match(s)).Success) wake = true;
        else if ((m = Rx($@"^(?:(?:set|put|create|make|add|start|i need|i want)(?: me| up)? )?(?:an?|the|my|another)? ?alarm (?:for |at |to )?{daily}{When}(?<daily2> every ?day| daily| every morning)?$").Match(s)).Success) { }
        else if ((m = Rx($@"^(?:(?:set|put|create|make|add)(?: me| up)? )(?:an?|the|my|another)? ?{Clocked} alarm$").Match(s)).Success)
            return For("set an alarm for " + Rx(@"^.*?(?=\d|half past|quarter)|alarm$").Replace(s, ""), now);      // "set a 6 am alarm"
        else if ((m = Rx($@"^(?:remind me|(?:set|put|create|make|add)(?: me)? (?:a|another) reminder) {daily}{When}(?<daily2> every ?day| daily)?(?:,? (?:to|that|about|for) (?<what>.+))?$").Match(s)).Success
              || (m = Rx($@"^(?:remind me|(?:set|put|create|make|add)(?: me)? (?:a|another) reminder) (?:to|that|about|for) (?<what>.+?),? {daily}{When}(?<daily2> every ?day| daily)?$").Match(s)).Success)
        {
            alarm = false;
            about = m.Groups["what"].Value.Trim(' ', ',', '.');
            // more than something to be told: another request, a condition, or a second time in it
            if (Rx(@"\b(if|when|whenever|every|until|unless|remind|alarm|timer)\b|\b(and|then)( then)? (open|close|play|pause|set|turn|start|stop|shut|restart|delete|move|send|show|tell|mute|lock|find|search|make|create|put)\b|\b(tomorrow|tonight|monday|tuesday|wednesday|thursday|friday|saturday|sunday|next|january|february|march|april|june|july|august|september|october|november|december)\b").IsMatch(about)) return null;
        }
        if (!m.Success || At(m, now, wake) is not { } at) return null;
        bool every = m.Groups["daily"].Success || m.Groups["daily2"].Success;
        // Bolt Watch keeps only a time of day: it goes off the next time the clock shows it
        var next = now.Date + at.TimeOfDay;
        if (next <= now) next = next.AddDays(1);
        if (!every && next.Date != at.Date) return null;
        string say = wake ? "Time to wake up" : alarm ? "Your alarm" : about.Length > 0 ? You(about) : "Your reminder";
        var args = new List<(string, string)> { ("when", "time"), ("at", at.ToString("HH:mm", CultureInfo.InvariantCulture)), ("say", say) };
        if (every) args.Add(("repeat", "true"));
        return new ToolCall("add_watch", [.. args]);
    }

    static string You(string s)
    {
        s = Rx(@"\bmy\b").Replace(s, "your");
        s = Rx(@"\bI'm\b|\bI am\b").Replace(s, "you're");
        s = Rx(@"\bI\b").Replace(s, "you");
        return char.ToUpperInvariant(s[0]) + s[1..];
    }

    /// <summary>The date and time meant. A bare "5" is the next 5 o'clock there is, morning or evening; "wake me up at 7" is the morning.</summary>
    static DateTime? At(Match m, DateTime now, bool wake)
    {
        if (m.Groups["unit"].Success)
        {
            string n = m.Groups["n"].Value.ToLowerInvariant();
            double count = n is "a" or "an" ? 1 : n == "half an" ? 0.5 : int.Parse(n);
            if (m.Groups["half"].Success) count += 0.5;
            double min = count * (m.Groups["unit"].Value.StartsWith('h') || m.Groups["unit"].Value.StartsWith('H') ? 60 : 1);
            return min is < 1 or >= 24 * 60 ? null : now.AddMinutes(min).AddSeconds(30);      // to the nearest minute
        }
        string day = (m.Groups["day"].Value + m.Groups["day2"].Value).ToLowerInvariant();
        string part = $"{m.Groups["dp"].Value} {m.Groups["dp2"].Value} {m.Groups["part"].Value} {(day.Contains("tonight") ? "tonight" : "")}".ToLowerInvariant();
        bool tomorrow = day.Contains("tomorrow"), today = day.Contains("today") || part.Contains("today") || part.Contains("tonight") || part.Contains("this ");
        int h, min0 = 0;
        bool fixedHalf;                                   // it's clear whether it's morning or evening
        if (m.Groups["word"].Success) { h = m.Groups["word"].Value.ToLowerInvariant() == "midnight" ? 0 : 12; fixedHalf = true; if (h == 0 && today) (today, tomorrow) = (false, true); }
        else
        {
            var c = Rx("^" + Clocked + "$").Match(m.Groups["clock"].Value.Trim());
            if (!c.Success) return null;
            h = int.Parse(c.Groups[2].Value);
            if (c.Groups[3].Success) min0 = int.Parse(c.Groups[3].Value);
            string to = c.Groups[1].Value.ToLowerInvariant(), half = (c.Groups[4].Value + c.Groups[5].Value).ToLowerInvariant();
            if (h > 23 || (half.Length > 0 && h is 0 or > 12)) return null;
            if (half == "pm" && h < 12) h += 12;
            if (half == "am" && h == 12) h = 0;
            fixedHalf = half.Length > 0 || h is 0 or > 12;
            if (!fixedHalf && Rx("morning").IsMatch(part)) { if (h == 12) h = 0; fixedHalf = true; }
            else if (!fixedHalf && Rx("afternoon|evening").IsMatch(part)) { if (h < 12) h += 12; fixedHalf = true; }
            else if (!fixedHalf && Rx("night").IsMatch(part)) { if (h is >= 6 and < 12) h += 12; else if (h == 12) h = 0; else return null; fixedHalf = true; }
            else if (!fixedHalf && wake) { if (h == 12) return null; fixedHalf = true; }
            if (to.Length > 0) { if (min0 > 0) return null; min0 = to[0] == 'h' ? 30 : to.EndsWith("past") ? 15 : 45; if (min0 == 45) h = (h + 23) % 24; }
        }
        var at = now.Date.AddDays(tomorrow ? 1 : 0).AddHours(h).AddMinutes(min0);
        if (fixedHalf) return at > now ? at : today ? null : at.AddDays(1);
        if (tomorrow) return h == 12 ? at : null;                                             // "tomorrow at 5": ask the AI, it may ask back
        while (at <= now) at = at.AddHours(12);
        return today && at.Date != now.Date ? null : at;
    }

    // ------------------------------------------------------------------ weather

    const string Day = @"(?<day>today|now|right now|outside|tonight|tomorrow|this weekend|on the weekend|at the moment|currently)";

    static ToolCall? Weather(string s)
    {
        string tail = $@"(?: (?:like|going to be|be|gonna be))*(?: {Day})*(?: (?:in|at|for) (?<place>[^\d,.?]+?))?(?: {Day.Replace("<day>", "<day2>")})*$";
        string ask;
        Match m;
        if ((m = Rx($@"^(?:(?:what's|whats|what is|what will|how's|how is|how will|tell me|show me|check|give me)(?: about)? )?(?:the )?(?:current )?(?:weather|forecast|weather forecast|weather report|temperature)(?: be)?{tail}").Match(s)).Success) ask = "sky";
        else if ((m = Rx($@"^(?:is it|is it going to|is it gonna|will it|does it look like|is there|will there be)(?: going to| be| any)* (?:rain|raining|rainy|rains)(?: ?fall)?{tail}").Match(s)).Success) ask = "rain";
        else if ((m = Rx($@"^(?:do i need|will i need|should i (?:take|bring|carry|get)|do i have to (?:take|carry|bring))(?: to (?:take|carry|bring))? (?:an?|my|the) (?:umbrella|raincoat|rain coat){tail}").Match(s)).Success) ask = "umbrella";
        else if ((m = Rx($@"^how (?:hot|cold|warm|cool) is it{tail}").Match(s)).Success) ask = "sky";
        else return null;
        string place = Rx(@"^the ").Replace(m.Groups["place"].Value.Trim(), "");
        string day = (m.Groups["day2"].Success ? m.Groups["day2"].Value : m.Groups["day"].Value).ToLowerInvariant();
        if (place.Split(' ').Length > 4 || Rx(@"\b(and|or|than|versus|compared|morning|afternoon|evening|week|days?|next|monday|tuesday|wednesday|thursday|friday|saturday|sunday|my|here|there|room|house|cpu|laptop|computer|pc)\b").IsMatch(place)) return null;
        day = day is "tonight" or "tomorrow" ? day : day.Contains("weekend") ? "weekend" : "today";
        if (ask == "rain" && Rx(@"^is it raining\b").IsMatch(s) && day == "today") ask = "raining";
        return new ToolCall("weather", ("place", place), ("day", day), ("ask", ask));
    }

    static ToolCall? Clock(string s)
    {
        var m = Rx(@"^(?:(?:what's|whats|what is|tell me|do you know) )?(?:what )?(?:the )?(?:current )?time(?: is it)?(?: right)?(?: now)? in (?<place>[^\d,.?]+?)(?: right now| now)?$").Match(s);
        string place = m.Groups["place"].Value.Trim();
        return !m.Success || place.Split(' ').Length > 4 || Rx(@"\b(minutes?|hours?|days?|and|or|morning|evening|if|when|total)\b").IsMatch(place) ? null : new ToolCall("time_in", ("place", place));
    }

    /// <summary>"Watching for 5:00 PM" as Bolt says it: "OK, I'll remind you at 5:00 PM".</summary>
    public static string Natural(ToolCall call, string title)
    {
        if (call.Name != "add_watch" || !title.StartsWith("Watching for ")) return title;
        if (call.Arg("when") != "time" || call.Arg("do").Length > 0) return title.Replace("Watching for ", "OK, watching for ");
        bool next = TimeSpan.TryParse(call.Arg("at"), out var t) && t <= DateTime.Now.TimeOfDay && call.Arg("repeat") != "true";
        string say = call.Arg("say");
        return title.Replace("Watching for ", say is "Your alarm" or "Time to wake up" ? "Alarm set for " : "OK, I'll remind you at ") + (next ? " tomorrow" : "")
             + (say is "" or "Your alarm" or "Time to wake up" or "Your reminder" ? "" : $": {char.ToLowerInvariant(say[0])}{say[1..]}");
    }
}
