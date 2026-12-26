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
    static readonly System.Collections.Concurrent.ConcurrentDictionary<string, Regex> Kept = new();
    static Regex Rx(string p) => Kept.GetOrAdd(p, x => new(x, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant));

    public static ToolCall? For(string raw, DateTime now)
    {
        string s = Rx(@"^\W*((hey|hi|okay|ok) )?(bolt\W+)?((please|so|and|can you|could you|will you|would you|bolt)\W+)*").Replace(raw.Replace('’', '\'').Trim(), "");
        if ((Messages.Save(raw) ?? Messages.Write(raw) ?? Messages.Call(raw)) is { } person) return person;
        s = Rx(@"[\s,.!?]*(\b(please|for me|thanks|thank you|bolt)[\s,.!?]*)*$").Replace(s, "");
        s = Rx(@"\b([ap])\.? ?m\b\.?").Replace(s, "$1m");
        s = OwnAnswers.Digits(s);
        return Later.For(s, now) ?? Reminder(s, now) ?? OnDay(s, now) ?? Weather(Rx(@" (?:near me|near here|around here|here|in my (?:city|town|area))(?= (?:today|tomorrow|tonight|now|this|right|on)\b|$)").Replace(s, ""), now) ?? NewEvent.For(s, now) ?? Clock(s) ?? Money(s) ?? List(s) ?? Calendar(s, now) ?? Notifications(s) ?? AboutPc(s) ?? MyDay(s) ?? Handy(s);
    }

    /// <summary>"Remind me to call the bank": what to remind about, when nothing says when. Bolt then asks for the time itself.</summary>
    public static string? WithoutTime(string raw)
    {
        raw = VoiceCommands.NumbersHeard(raw);
        string s = Rx(@"^\W*((hey|hi|okay|ok) )?(bolt\W+)?((please|so|and|can you|could you|will you|would you|bolt)\W+)*").Replace(raw.Replace('’', '\'').Trim(), "").TrimEnd('.', '!', '?', ' ');
        var m = Rx(@"^(?:remind me|(?:set|put|create|make|add)(?: me)? (?:a|another) reminder) (?:to|that|about|for) (?<what>.+)$").Match(s);
        string what = m.Groups["what"].Value;
        return !m.Success || More.IsMatch(what) || Rx(@"\b(at|in|by|before|after|around) (\d|an? (hour|minute)|half|noon|midnight|one|two|three|four|five|six|seven|eight|nine|ten|eleven|twelve)|\b(today|later|soon|morning|afternoon|evening|night|o'?clock|week|month)\b|\d ?(am|pm)\b").IsMatch(what) ? null : what;
    }

    /// <summary>The answer to "When should I remind you?": "at 6:30 in the evening", "tomorrow", "in an hour", "on Friday at 5".</summary>
    public static ToolCall? WithTime(string what, string when, DateTime now)
    {
        when = Rx(@"^\W*(remind me |make it |let's say |say |maybe |how about )?").Replace(when.Trim().TrimEnd('.', '!', '?', ' '), "");
        return For($"remind me {when} to {what}", now) ?? For($"remind me at {when} to {what}", now);
    }

    // ------------------------------------------------------------------ another day

    const string WeekDays = "monday|tuesday|wednesday|thursday|friday|saturday|sunday";
    static readonly string[] Months = ["january", "february", "march", "april", "may", "june", "july", "august", "september", "october", "november", "december"];
    static string AnyMonth => string.Join("|", Months.Select(m => m.Length > 4 ? $"{m}|{m[..3]}" : m));

    /// <summary>
    /// "Remind me on Friday at 5 pm to …", "every Monday at 9", "on 3 January", "in two weeks". The day is read here and "tomorrow" or "every day" put
    /// in its place, so everything else is understood the same way; then the real day goes back in. A reminder without a time is for 9 in the morning,
    /// 3 in the afternoon, 6 in the evening or 9 at night.
    /// </summary>
    static ToolCall? OnDay(string s, DateTime now)
    {
        if (!Rx(@"^(remind me|wake me|(set|put|create|make|add|start)\b.*\b(reminder|alarm)\b)").IsMatch(s)) return null;
        string on = "", plain = s;
        var m = Rx($@"\b(?:on |for )?every (?<d>weekday|week day|weekend|(?:{WeekDays})(?:(?:,| and|, and) (?:every )?(?:{WeekDays}))*)s?\b|\bon (?<d>weekdays|weekends|(?:{WeekDays})s(?: and (?:{WeekDays})s)*)\b").Match(s);
        if (m.Success)
        {
            string d = m.Groups["d"].Value.ToLowerInvariant();
            on = d.StartsWith("weekend") ? "sat,sun" : d.StartsWith("week") ? "mon,tue,wed,thu,fri" : string.Join(",", Rx(WeekDays).Matches(d).Select(x => x.Value[..3]));
            plain = s[..m.Index] + "every day" + s[(m.Index + m.Length)..];
        }
        else if (Date(s, now) is var (date, at, length))
        {
            on = date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
            plain = s[..at] + "tomorrow" + s[(at + length)..];
        }
        plain = Rx(@"\s+").Replace(plain, " ").Trim();
        var call = plain == s ? null : Reminder(plain, now);
        if (call is null && Rx(@"^(remind me|(set|put|create|make|add)\b.*\breminder\b)").IsMatch(s))
            call = Reminder(Rx(@"\btomorrow(?: (morning|afternoon|evening|night))?\b|\bevery day\b").Replace(plain, x => (x.Value[0] is 'e' or 'E' ? "every day" : "tomorrow") + " at " + x.Groups[1].Value.ToLowerInvariant() switch { "afternoon" => "3 pm", "evening" => "6 pm", "night" => "9 pm", _ => "9 am" }, 1), now);
        if (call is null || on.Length == 0) return call;
        if (Watches.Day(on) is { } day && day == now.Date && TimeSpan.Parse(call.Arg("at")) <= now.TimeOfDay)
        {
            if (!Rx($@"\b({WeekDays})\b").IsMatch(s)) return null;
            on = day.AddDays(7).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);      // it's Friday evening: "on Friday at 9 am" is next week's
        }
        return new ToolCall(call.Name, [.. call.Args.Where(a => a.Key != "on").Select(a => (a.Key, a.Value)), ("on", on)]);
    }

    /// <summary>The day, when these words name one and nothing else: "tomorrow", "on 12 March", "next Friday".</summary>
    internal static DateTime? Whole(string s, DateTime now)
    {
        string w = s.Trim().ToLowerInvariant();
        if (w is "today" or "tomorrow") return now.Date.AddDays(w == "today" ? 0 : 1);
        return Date(s, now) is var (date, at, length) && at == 0 && length == s.Trim().Length ? date : null;
    }

    /// <summary>The first day named in the sentence, and where it stands.</summary>
    static (DateTime Date, int At, int Length)? Date(string s, DateTime now)
    {
        (DateTime, int, int) Found(DateTime d, Match m) => (d, m.Index, m.Length);
        var today = now.Date;
        if (Rx(@"\b(?:on )?(?:the )?day after tomorrow\b").Match(s) is { Success: true } a) return Found(today.AddDays(2), a);
        if (Rx(@"\bin (?<n>\d{1,2}|an?|one) (?<u>day|week)s?\b(?: time)?").Match(s) is { Success: true } i)
            return Found(today.AddDays((int.TryParse(i.Groups["n"].Value, out int k) ? k : 1) * (i.Groups["u"].Value.ToLowerInvariant() == "week" ? 7 : 1)), i);
        var dm = Rx($@"\b(?:on )?(?:the )?(?<d>\d{{1,2}})(?:st|nd|rd|th)?(?: of)? (?<m>{AnyMonth})\b(?:,? (?<y>20\d\d))?").Match(s);
        if (!dm.Success) dm = Rx($@"\b(?:on )?(?<m>{AnyMonth}) (?:the )?(?<d>\d{{1,2}})(?:st|nd|rd|th)?\b(?! ?(?:am|pm|:))(?:,? (?<y>20\d\d))?").Match(s);
        if (dm.Success)
        {
            int month = Array.FindIndex(Months, x => x.StartsWith(dm.Groups["m"].Value[..3], StringComparison.OrdinalIgnoreCase)) + 1, d = int.Parse(dm.Groups["d"].Value);
            int year = dm.Groups["y"].Success ? int.Parse(dm.Groups["y"].Value) : now.Year;
            if (d < 1 || d > DateTime.DaysInMonth(year, month)) return null;
            var at = new DateTime(year, month, d);
            if (at < today) { if (dm.Groups["y"].Success || d > DateTime.DaysInMonth(year + 1, month)) return null; at = new DateTime(year + 1, month, d); }
            return Found(at, dm);
        }
        if (Rx(@"\bon the (?<d>\d{1,2})(?:st|nd|rd|th)\b").Match(s) is { Success: true } th)
        {
            int d = int.Parse(th.Groups["d"].Value);
            for (int n = 0; n < 3 && d is >= 1 and <= 31; n++)
            {
                var first = new DateTime(now.Year, now.Month, 1).AddMonths(n);
                if (d <= DateTime.DaysInMonth(first.Year, first.Month) && first.AddDays(d - 1) >= today) return Found(first.AddDays(d - 1), th);
            }
            return null;
        }
        if (Rx($@"\b(?:on )?(?:(?<next>next)|this(?: coming)?|coming)? ?(?<w>{WeekDays})\b(?!'s)").Match(s) is { Success: true } w)
        {
            var day = Enum.Parse<DayOfWeek>(w.Groups["w"].Value, true);
            int ahead = ((int)day - (int)today.DayOfWeek + 7) % 7;
            // "next Friday", said on a Wednesday, is the one in next week
            if (w.Groups["next"].Success) ahead = ahead == 0 ? 7 : ((int)today.DayOfWeek + 6) % 7 + ahead <= 6 ? ahead + 7 : ahead;
            int skip = w.Value.Length - w.Value.TrimStart().Length;
            return (today.AddDays(ahead), w.Index + skip, w.Length - skip);
        }
        return null;
    }

    // ------------------------------------------------------------------ alarms and reminders

    const string Part = @"(?: (?:in the )?(morning|afternoon|evening)| (?:at )?(night)| (tonight|today))?";
    const string Clocked = @"(?:(half past|quarter past|quarter to) )?(\d{1,2})(?:(?::|\.| )([0-5]\d))?(?: ?(am|pm))?(?: ?o'?clock)?(?: ?(am|pm))?";
    /// <summary>"6 am", "tomorrow at 7:30", "half past 5 in the evening", "noon", "in 20 minutes".</summary>
    const string When = @"(?:in (?:(?<n>\d{1,3}|an?|half an) (?<unit>minutes?|mins?|hours?)(?<half> and a half)?)(?: from now)?" +
                        @"|(?:(?<day>tomorrow|today|tonight)(?: (?<dp>morning|afternoon|evening|night))? )?(?:(?:at|for|by|around) )?(?:(?<word>noon|midday|midnight)|" + "(?<clock>" + Clocked + ")" + @"(?<part>(?: (?:in the |this |at )?(?:morning|afternoon|evening|night|tonight|today))?))(?<day2> tomorrow(?: (?<dp2>morning|afternoon|evening|night))?)?)";

    /// <summary>More than something to be told: a condition, a second request, or another time.</summary>
    static readonly Regex More = Rx(@"\b(if|when|whenever|every|until|unless|remind|alarm|timer)\b|\b(and|then)( then)? (open|close|play|pause|set|turn|start|stop|shut|restart|delete|move|send|show|tell|mute|lock|find|search|make|create|put)\b|\b(tomorrow|tonight|monday|tuesday|wednesday|thursday|friday|saturday|sunday|next|january|february|march|april|june|july|august|september|october|november|december)\b");

    static ToolCall? Reminder(string s, DateTime now)
    {
        const string back = @"(?:when|as soon as|once|after|next time|the next time) (?:i'm|i am|i|we're|we are|we) (?:back|get back|come back|return|get home|come home|reach home|home|at home|at my desk|get in)(?: again)?(?: (?:home|from [a-z ]{2,20}?|(?:to|at|on) (?:my |the |this )?(?:desk|pc|laptop|computer|room|house)))?";
        var b = Rx($@"^remind me {back},? (?:to|that|about) (?<what>.+)$").Match(s);
        if (!b.Success) b = Rx($@"^remind me (?:to|that|about) (?<what>.+?),? {back}$").Match(s);
        if (b.Success) return More.IsMatch(b.Groups["what"].Value) || Rx(@"\b(?:at|in|by) \d").IsMatch(s) ? null : new ToolCall("add_watch", ("when", "back"), ("say", You(b.Groups["what"].Value.Trim(' ', ',', '.'))));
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
            if (More.IsMatch(about)) return null;
        }
        if (!m.Success || At(m, now, wake, alarm) is not { } at) return null;
        bool every = m.Groups["daily"].Success || m.Groups["daily2"].Success;
        // Bolt Watch keeps only a time of day: it goes off the next time the clock shows it
        var next = now.Date + at.TimeOfDay;
        if (next <= now) next = next.AddDays(1);
        string say = wake ? "Time to wake up" : alarm ? "Your alarm" : about.Length > 0 ? You(about) : "Your reminder";
        var args = new List<(string, string)> { ("when", "time"), ("at", at.ToString("HH:mm", CultureInfo.InvariantCulture)), ("say", say) };
        if (every) args.Add(("repeat", "true"));
        else if (next.Date != at.Date) args.Add(("on", at.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)));
        return new ToolCall("add_watch", [.. args]);
    }

    internal static string You(string s)
    {
        s = Rx(@"\bmy\b").Replace(s, "your");
        s = Rx(@"\bI'm\b|\bI am\b").Replace(s, "you're");
        s = Rx(@"\bI\b").Replace(s, "you");
        return char.ToUpperInvariant(s[0]) + s[1..];
    }

    /// <summary>The date and time meant. A bare "5" is the next 5 o'clock there is, morning or evening; "wake me up at 7" is the morning.</summary>
    static DateTime? At(Match m, DateTime now, bool wake, bool alarm)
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
        // "tomorrow at 5": an alarm rings in the morning, a reminder comes when people are up. Bolt says "5:00 PM" back, so a wrong guess is heard
        if (tomorrow) return h == 12 || alarm || h >= 7 ? at : at.AddHours(12);
        while (at <= now) at = at.AddHours(12);
        return today && at.Date != now.Date ? null : at;
    }

    // ------------------------------------------------------------------ weather

    const string Day = @"(?<day>(?:today|tomorrow|this|(?:on |this )?(?:monday|tuesday|wednesday|thursday|friday|saturday|sunday)) (?:in the )?(?:morning|afternoon|evening|night)|(?:on |this )?(?:monday|tuesday|wednesday|thursday|friday|saturday|sunday)|today|now|right now|outside|tonight|tomorrow|this weekend|on the weekend|at the moment|currently)";

    static ToolCall? Weather(string s, DateTime now)
    {
        string tail = $@"(?: (?:like|going to be|be|gonna be))*(?: {Day})*(?: (?:in|at|for) (?<place>[^\d,.?]+?))?(?: {Day.Replace("<day>", "<day2>")})*$";
        string ask;
        Match m;
        if (Rx(@"^(?:(?:what's|whats|what is|what will|how's|how is|how will|tell me|show me|check|give me)(?: about)? )?(?:the )?(?:weather|forecast|weather forecast|weather report)(?: be)?(?: like| look(?:ing)?(?: like)?)?(?: (?:in|at) (?<place>[^\d,.?]+?))?(?: for)?(?: the| this| next)? (?:week|coming week|next few days|few days|seven days|7 days)(?: (?:in|at|for) (?<place>[^\d,.?]+?))?$|^(?:what's|what is) (?:the |this )?week(?:'s| ly|ly)? (?:weather|forecast)(?: (?:in|at|for) (?<place>[^\d,.?]+?))?$").Match(s) is { Success: true } week)
        {
            string where = Rx(@"^the ").Replace(week.Groups["place"].Value.Trim(), "");
            return where.Split(' ').Length > 4 || Rx(@"\b(and|or|than|my)\b").IsMatch(where) ? null : new ToolCall("weather", ("place", where), ("day", "today"), ("ask", "week"));
        }
        if ((m = Rx($@"^(?:(?:what's|whats|what is|what will|how's|how is|how will|tell me|show me|check|give me)(?: about)? )?(?:the )?(?:current )?(?:weather|forecast|weather forecast|weather report|temperature)(?: be)?{tail}").Match(s)).Success) ask = "sky";
        else if ((m = Rx($@"^(?:is it|is it going to|is it gonna|will it|does it look like|is there|will there be)(?: going to| be| any)* (?:rain|raining|rainy|rains)(?: ?fall)?{tail}").Match(s)).Success) ask = "rain";
        else if ((m = Rx($@"^(?:do i need|will i need|should i (?:take|bring|carry|get)|do i have to (?:take|carry|bring))(?: to (?:take|carry|bring))? (?:an?|my|the) (?:umbrella|raincoat|rain coat){tail}").Match(s)).Success) ask = "umbrella";
        else if ((m = Rx($@"^how (?:hot|cold|warm|cool) is it{tail}").Match(s)).Success) ask = "sky";
        else if ((m = Rx($@"^(?:(?:what time|when)(?: is| does| will| was)?|what's|what is) (?:the )?(?:time of )?(?:sun ?(?<up>rises?|come up|comes up)|sun ?(?:sets?|go down|goes down))(?: be)?{tail}").Match(s)).Success) ask = m.Groups["up"].Success ? "sunrise" : "sunset";
        else if ((m = Rx($@"^(?:(?:what's|whats|what is|how's|how is|check|tell me) )?(?:the )?(?:current )?(?:air quality(?: index)?|aqi|air pollution|pollution(?: level)?|air){tail}").Match(s)).Success && !Rx(@"^(the )?(air|pollution)$").IsMatch(s)) ask = "air";
        else if ((m = Rx($@"^(?:(?:what's|whats|what is|how's|how is|check|tell me|how high is) )?(?:the )?(?:current )?(?:uv(?: index| level| rays)?|ultraviolet(?: index)?){tail}").Match(s)).Success
              || (m = Rx($@"^(?:do i need|will i need|should i (?:wear|use|put on|take)) (?:any |some )?(?:sun ?screen|sun ?block|sun ?cream){tail}").Match(s)).Success) ask = "uv";
        else if ((m = Rx($@"^(?:(?:what's|whats|what is|how's|how is|check|tell me) (?:the )?(?:current )?(?:wind|wind speed)|how (?:windy|strong is the wind)(?: is it| will it be)?|(?:is it|will it be)(?: very| too| going to be)? windy){tail}").Match(s)).Success) ask = "wind";
        else if ((m = Rx($@"^(?:(?:what's|whats|what is|how's|how is|check|tell me) (?:the )?(?:current )?humidity(?: level)?|how humid is it|is it(?: very| too)? humid){tail}").Match(s)).Success) ask = "humid";
        else if ((m = Rx($@"^(?:how (?:hot|warm) (?:will|does|is) it (?:get|be|going to get|going to be|gonna be|gonna get)|(?:what's|what is|what will be) (?:the |today's )?(?:high|highest temperature|maximum temperature)(?: be)?){tail}").Match(s)).Success) ask = "high";
        else if ((m = Rx($@"^(?:how (?:cold|cool) (?:will|does|is) it (?:get|be|going to get|going to be|gonna be|gonna get)|(?:what's|what is|what will be) (?:the |today's )?(?:low|lowest temperature|minimum temperature)(?: be)?){tail}").Match(s)).Success) ask = "low";
        else if ((m = Rx($@"^(?:do i need|will i need|should i (?:take|bring|carry|get|wear|put on)|do i have to (?:take|wear))(?: to (?:take|wear|carry|bring))? (?:an?|my|the) (?:warm |light )?(?:jacket|sweater|coat|hoodie|pullover|shawl){tail}").Match(s)).Success) ask = "jacket";
        else return null;
        string place = Rx(@"^the ").Replace(m.Groups["place"].Value.Trim(), "");
        string day = (m.Groups["day2"].Success ? m.Groups["day2"].Value : m.Groups["day"].Value).ToLowerInvariant();
        if (place.Split(' ').Length > 4 || Rx(@"\b(and|or|than|versus|compared|morning|afternoon|evening|week|days?|next|monday|tuesday|wednesday|thursday|friday|saturday|sunday|my|here|there|room|house|cpu|laptop|computer|pc)\b").IsMatch(place)) return null;
        string part = Rx(@"\b(morning|afternoon|evening|night)$").Match(day).Value;
        string date = Rx($@"\b({WeekDays})\b").Match(day) is { Success: true } wd && Date("on " + wd.Value, now) is var (on, _, _) ? on.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)
            : day.Contains("tomorrow") ? "tomorrow" : day == "tonight" ? day : day.Contains("weekend") ? "weekend" : "today";
        day = part.Length > 0 && ask is not ("sunrise" or "sunset" or "air") ? $"{date} {part}" : date;
        if (ask is "uv" or "wind" or "humid" or "high" or "low") day = date is "tonight" or "weekend" ? ask is "low" or "high" && date == "tonight" ? "tonight" : "" : ask is "low" or "high" ? day : date;
        if (day.Length == 0 || ask == "humid" && day != "today") return null;
        if (ask == "air" && day != "today") return null;                  // there is only the air of now
        if (ask == "rain" && Rx(@"^is it raining\b").IsMatch(s) && day == "today") ask = "raining";
        return new ToolCall("weather", ("place", place), ("day", day), ("ask", ask));
    }

    static ToolCall? Clock(string s)
    {
        if (Rx(@"^(?:what's|what is|tell me) the time difference (?:between (?<b>[^\d,.?]+?) and (?<a>[^\d,.?]+)|(?:with|to|from here to) (?<a>[^\d,.?]+))$").Match(s) is { Success: true } gap)
            return new ToolCall("time_in", ("place", gap.Groups["a"].Value), ("than", Rx("^(here|me|us|my city)?$").IsMatch(gap.Groups["b"].Value) ? "here" : gap.Groups["b"].Value));
        var m = Rx(@"^(?:(?:what's|whats|what is|tell me|do you know) )?(?:what )?(?:the )?(?:current )?time(?: is it)?(?: right)?(?: now)? in (?<place>[^\d,.?]+?)(?: right now| now)?$").Match(s);
        string place = m.Groups["place"].Value.Trim();
        return !m.Success || place.Split(' ').Length > 4 || Rx(@"\b(minutes?|hours?|days?|and|or|morning|evening|if|when|total)\b").IsMatch(place) ? null : new ToolCall("time_in", ("place", place));
    }

    // ------------------------------------------------------------------ money, lists, calendar

    static ToolCall? Money(string s)
    {
        s = Rx(@"([$€£₹]) ?(\d[\d,.]*\d|\d)").Replace(s, x => $"{x.Groups[2].Value} {x.Groups[1].Value switch { "$" => "dollars", "€" => "euros", "£" => "pounds", _ => "rupees" }}");
        s = Rx(@"(?<=\d),(?=\d{2,3}\b)").Replace(s, "");
        const string N = @"\d+(?:\.\d+)?|an?|one";
        string cur = Currencies.Any;
        var m = Rx($@"^(?:convert|exchange|change|what's|what is|what are|how much is|how much are|how much)? ?(?:the )?(?:value of |price of )?(?<n>{N})? ?(?<a>{cur}) (?:in|to|into|worth in|is in|equals? in) (?<b>{cur})(?: today| now)?$").Match(s);
        if (!m.Success) m = Rx($@"^how many (?<b>{cur}) (?:is|are|are in|is in|are there in|in|for|do i get for|will i get for|can i get for) (?<n>{N}) (?<a>{cur})(?: today| now)?$").Match(s);
        if (!m.Success) m = Rx($@"^(?:what's|what is|how much is|tell me|check)? ?(?:the |an? |one )?(?:current )?(?<a>{cur}) (?:exchange rate|rate|price|worth)(?: (?:in|to) (?<b>{cur}))?(?: today| now)?$").Match(s);
        if (!m.Success) return null;
        string from = Currencies.Code(m.Groups["a"].Value)!, to = m.Groups["b"].Success ? Currencies.Code(m.Groups["b"].Value)! : Currencies.Here;
        string n = m.Groups["n"].Value is "" or "a" or "an" or "one" ? "1" : m.Groups["n"].Value;
        return from == to ? null : new ToolCall("convert_money", ("amount", n), ("from", from), ("to", to));
    }

    const string AList = @"(?:my |the |our )?(?<list>shopping|grocery|groceries|to[- ]?do|packing|task|tasks|wish|reading|watch|christmas|gift)(?: ?list)";

    static ToolCall? List(string s)
    {
        ToolCall Do(string action, Match m) => new("my_list", ("list", m.Groups["list"].Value.ToLowerInvariant()), ("action", action), ("items", m.Groups["x"].Value.Trim()));
        Match m;
        if ((m = Rx($@"^(?:add|put|write|include) (?<x>.+?) (?:to|on|in|into|onto) {AList}$").Match(s)).Success) return More.IsMatch(m.Groups["x"].Value) ? null : Do("add", m);
        if ((m = Rx($@"^(?:remove|delete|take|cross|scratch|check|tick) (?<x>.+?) (?:off|from|out of|off of) {AList}$").Match(s)).Success) return Do("remove", m);
        if ((m = Rx($@"^(?:clear|empty|delete|erase|reset|throw away) (?:everything (?:on|from) |all of )?{AList}$").Match(s)).Success) return Do("clear", m);
        if ((m = Rx($@"^(?:(?:what's|what is|what do i have|what have i got|is there anything|do i have anything) (?:on|in) |read(?: me| out)? |show(?: me)? |tell me |open |what's |what is )?{AList}$").Match(s)).Success) return Do("read", m);
        return null;
    }

    static ToolCall? Calendar(string s, DateTime now)
    {
        const string thing = @"(?:meetings?|appointments?|events?|classes|class|calls?)";
        if (Rx($@"^(?:when(?:'s| is)|what(?:'s| is)|tell me|show me) (?:my |the )?next (?:meeting|appointment|event|class|calendar event)$").IsMatch(s)) return new ToolCall("calendar", ("day", "next"));
        string day = $@"(?<day>today|tomorrow|this week|the week|(?:on |this )?(?:{WeekDays}))";
        var m = Rx($@"^(?:(?:what's|what is|what do i have|do i have anything|is there anything|anything|what have i got) (?:on |in )?(?:my |the )?(?:calendar|schedule|agenda)|(?:show me |check |open |read(?: me)? |tell me )?my (?:calendar|schedule|agenda)|(?:do i have|have i got|are there) (?:any |an? )?{thing}(?: on my calendar)?|what {thing} do i have|what do i have (?:on|planned|going on))(?: for)?(?: {day})?$").Match(s);
        if (!m.Success || Rx("^open ").IsMatch(s)) return null;
        string d = m.Groups["day"].Value.ToLowerInvariant();
        return new ToolCall("calendar", ("day", d is "" or "today" ? "today" : d == "tomorrow" ? d : d.Contains("week") ? "week" : Date(d, now) is var (on, _, _) ? on.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) : "today"));
    }

    static ToolCall? Notifications(string s)
    {
        const string any = @"(?:notifications?|messages?|alerts?)";
        ToolCall Do(string from, bool last) => new("read_notifications", ("from", from), ("last", last ? "true" : ""));
        if (Rx($@"^(?:do i have|have i got|are there|is there|any|got any)(?: any| a)?(?: new| unread)?(?: {any})(?: (?:right )?now| today| for me)?$|^(?:read|check|show|tell)(?: me)?(?: out)? (?:my |the |all my )?(?:new |latest |last |recent |unread )?(?:notifications|messages|alerts)(?: to me)?$|^what (?:did i miss|have i missed)$|^what(?:'s| is| are) (?:my |the )?(?:new |latest |recent )?(?:notifications|messages)$|^any(?:thing)? new(?: messages| notifications)?(?: for me)?$|^did (?:anyone|anybody|someone|somebody) (?:text|message|write to|write) me$").IsMatch(s)) return Do("", false);
        var m = Rx($@"^(?:do i have|have i got|are there|any)(?: any| a)?(?: new| unread)? {any} (?:from|on|in) (?<w>[^\d,.?]+)$").Match(s);
        if (!m.Success) m = Rx($@"^(?:read|show|tell)(?: me)?(?: out)? (?:my |the )?(?:new |latest |recent |unread )?(?<w>whatsapp|telegram|gmail|outlook|teams|slack|discord|instagram|signal|messenger) (?:messages|notifications)$").Match(s);
        if (!m.Success) m = Rx($@"^did (?<w>[^\d,.?]+?) (?:text|message|write to|write) me(?: back)?$").Match(s);
        if (m.Success) return m.Groups["w"].Value.Split(' ').Length > 3 ? null : Do(m.Groups["w"].Value, false);
        m = Rx($@"^(?:read|show|tell|play)(?: me)?(?: out)? (?:my |the )?(?:last|latest|newest) (?:notification|message)(?: (?:from|on) (?<w>[^\d,.?]+))?$|^what(?:'s| is| was) (?:my |the )?(?:last|latest|newest) (?:notification|message)(?: (?:from|on) (?<w>[^\d,.?]+))?$|^what did (?<w>[^\d,.?]+?) (?:text|message|write|send)(?: me)?$").Match(s);
        return m.Success && m.Groups["w"].Value.Split(' ').Length <= 3 ? Do(m.Groups["w"].Value, true) : null;
    }

    static ToolCall? Handy(string s)
    {
        if (Rx(@"^(?:is it|how) (?:very |too |really |so )?(?:hot|cold|warm|cool|chilly|windy|sunny|cloudy|humid)(?: is it)?(?: outside| out| out there)?(?: today| right now| now)?$").IsMatch(s)) return new("weather", ("day", "today"), ("ask", "sky"));
        if (Rx(@"^how (?:long|much time)(?: is left| left| is it)? (?:until|till|to|before) (?:my |the )?(?:next )?alarm(?: rings| goes off)?$|^when (?:is|does|will) (?:my |the )?(?:next )?alarm(?: set for| set| ring| go off)?$").IsMatch(s)) return new("list_watches", ("kind", "alarm"));
        if (Rx(@"^(?:empty|clear|clean)(?: out)?(?: my| the)? (?:recycle bin|recycling bin|trash|bin|trash can)$").IsMatch(s)) return new("empty_recycle_bin");
        if (Rx(@"^(?:safely )?(?:eject|remove|unmount|disconnect)(?: my| the)? (?:usb|pen ?drive|flash drive|thumb drive|usb (?:drive|stick|device)|sd card|memory card)(?: safely)?$").IsMatch(s)) return new("eject_usb");
        if (Rx(@"^read(?: me)?(?: out)? (?:my |the )?(?:(?:last|latest|recent|newest) )?notes?(?: to me| aloud| out loud)?$|^what(?:'s| is| are| were) (?:in )?my notes$|^what (?:did i|have i) (?:note|noted|write down|written down)(?: down)?(?: today| yesterday)?$").IsMatch(s)) return new("read_notes");
        if (Rx(@"^(?:what(?:'s| is)|read)(?: me)?(?: out)?(?: on| in)?(?: my| the) clipboard$|^what (?:did i just copy|have i copied)$|^read (?:me )?what i copied$").IsMatch(s)) return new("read_clipboard");

        const string here = @"(?:settings?|control panel|folders?|desktop|page|menu|files?|tab|website|app|window|start|home|bios|taskbar)";
        var m = Rx(@"^(?:(?:get|give|show|find|open)(?: me)? )?(?:the )?(?:directions?|route|way|map) (?:to|for) (?<to>.+?)(?: from (?<from>.+))?$|^how (?:do|can|would) i (?:get|go|drive|travel) to (?<to>.+?)(?: from (?<from>.+))?$|^navigate to (?<to>.+)$|^(?:how(?:'s| is)|what(?:'s| is)|check|show me)(?: the)? traffic(?: like)? to (?<to>.+)$|^how (?:long|much time) (?:(?:does it take|will it take|would it take|is it) (?:me )?to (?:get to|go to|drive to|travel to|walk to|reach)|is the (?:drive|walk|trip|way) to) (?<to>[a-z][a-z ]+?)(?: from (?<from>[a-z][a-z ]+?))?(?: by (?:car|bus|train|road|foot|bike))?$|^how far (?:is|away is) (?<to>(?!(?:the )?(?:moon|sun|stars?|mars|venus|jupiter|saturn|space|galaxy|milky way|horizon)\b)[a-z][a-z ]+?)(?: from (?:here|me|my place|home))$").Match(s);
        if (m.Success && !Rx($@"\b{here}\b").IsMatch(m.Groups["to"].Value) && VoiceCommands.Site(m.Groups["to"].Value) is null)
        {
            var closest = Rx(@"^(?:the |a )?(?:nearest|closest) (.+)$").Match(m.Groups["to"].Value);
            return closest.Success ? new("open_map", ("find", closest.Groups[1].Value)) : new("open_map", ("to", Place(m.Groups["to"].Value)), ("from", Rx(@"^(?:here|me|home|my (?:place|home|house))$").IsMatch(m.Groups["from"].Value) ? "" : Place(m.Groups["from"].Value)));
        }
        s = Rx(@"^where (?:can|could|do|should) (?:i|we) (?:get|buy|find|eat|have|drink|go for|park|fill)(?: some| a| an| good)? (?=.+ (?:near|around|close|nearby))").Replace(s, "find ");
        m = Rx(@"^(?:(?:find|show|search for|look for|get|where(?:'s| is| are)|what(?:'s| is| are)|are there|is there|list)(?: me)? )?(?:(?:the|a|an|any|some|good|nice|nearest|closest) )*(?<w>[a-z' ]{3,40}?) (?:near me|nearby|near here|around here|close to me|around me|close by)$|^(?:find|show|where(?:'s| is))(?: me)? (?:the |a )?(?:nearest|closest) (?<w>[a-z' ]{3,40})$").Match(s);
        if (m.Success && !Rx($@"\b({here}|phone|mouse|cursor|event|weather|temperature|bluetooth|device|network|wi-?fi|people|share|rain|snow|storm|hot|cold|forecast|news|time|happening|today|tomorrow)s?\b|^(will|is|are|was|does|do|did|what|how|when|who|why|can|should|if)\b").IsMatch(m.Groups["w"].Value)) return new("open_map", ("find", m.Groups["w"].Value));
        return null;
    }

    /// <summary>"bengaluru" → "Bengaluru", "home" stays (Google Maps knows the user's own).</summary>
    static string Place(string p) => System.Globalization.CultureInfo.InvariantCulture.TextInfo.ToTitleCase(Regex.Replace(p, "^the ", ""));

    static ToolCall? MyDay(string s) =>
        Rx(@"^good morning(?: everyone| buddy| bro)?$").IsMatch(s) ? new("my_day", ("greet", "true"))
        : Rx(@"^(?:how(?:'s| is| does)|what(?:'s| is| does)) my day(?: look(?:ing)?)?(?: like)?(?: today)?$|^(?:give me |tell me |read me |what's |play )?(?:my |the |a )?(?:(?:morning|daily|day) (?:briefing|brief|summary|update)|briefing)(?: please)?$|^brief me(?: on my day)?$|^(?:what's|what is) (?:happening|going on|up|on) today$|^(?:what do i have|what have i got) (?:for )?today$|^(?:start|plan) my day$|^tell me about my day$").IsMatch(s) ? new("my_day") : null;

    static ToolCall? AboutPc(string s)
    {
        const string pc = @"(?:(?:my|this|the) )?(?:laptop|pc|computer|machine|system|windows pc)";
        string? what =
            Rx($@"^how much (?:ram|memory) (?:does {pc} have|do i have|is (?:there )?(?:in|on) {pc}|is (?:free|left)|have i got)(?: left| free)?$|^(?:what's|what is) (?:my|the) ram(?: size)?$").IsMatch(s) ? "memory"
            : Rx($@"^(?:what|which)(?:'s| is)?(?: my| the)? (?:processor|cpu)(?: (?:do i have|does {pc} have|is (?:in )?{pc}|is this))?$|^(?:what's|what is) (?:my|the) (?:processor|cpu)$").IsMatch(s) ? "processor"
            : Rx($@"^(?:what|which)(?:'s| is)?(?: my| the)? (?:graphics card|gpu|video card|graphics)(?: (?:do i have|does {pc} have|is (?:in )?{pc}))?$").IsMatch(s) ? "graphics"
            : Rx($@"^(?:what|which) (?:version of windows|windows version|windows)(?: (?:do i have|is this|am i (?:on|using|running)|does {pc} have|is on {pc}))?$|^(?:what's|what is) (?:my|the) windows version$").IsMatch(s) ? "windows"
            : Rx($@"^how long (?:has|have) (?:{pc}|my laptop) been (?:on|running|up)$|^when did i last restart(?: {pc})?$|^(?:what's|what is) (?:my|the) uptime$").IsMatch(s) ? "uptime"
            : Rx($@"^(?:what's|what is|tell me|show me) (?:my|the|this pc's|my laptop's) (?:local )?ip(?: address)?$").IsMatch(s) ? "address"
            : Rx(@"^(?:what|which)(?:'s| is)? (?:my |the )?(?:wi-?fi|network|internet)(?: network| name)*(?: am i (?:on|connected to|using)| is this| (?:is this|this) (?:pc|laptop|computer) (?:on|connected to))?$|^(?:am i|are we|is (?:this|my) (?:pc|laptop|computer)) (?:online|offline|connected(?: to (?:the |my )?(?:internet|wi-?fi|network|web))?|on (?:the )?(?:internet|wi-?fi))$|^is (?:the |my )?(?:internet|wi-?fi)(?: connection)? (?:working|on|connected|down|up)$").IsMatch(s) ? "network"
            : Rx(@"^(?:what's|what is|tell me|show me) (?:my|the) (?:public|external|internet) ip(?: address)?$").IsMatch(s) ? "public address"
            : Rx($@"^why(?:'s| is) {pc} (?:so |very |really |running |being |getting )*(?:slow|laggy|lagging|slowing down|hot|hanging|loud|noisy)(?: today)?$|^what(?:'s| is) (?:slowing (?:down )?{pc}(?: down)?|(?:using|eating|taking)(?: up)? (?:all |so much |the most |most of |up )*(?:my |the )?(?:cpu|processor|memory|ram|battery))$|^(?:which|what) (?:apps?|programs?|app is|program is) (?:is |are |use |uses |using |taking )*(?:the most |most |all |so much )*(?:my |the )?(?:cpu|processor|memory|ram)$").IsMatch(s) ? "busy" : null;
        return what is null ? null : new ToolCall("about_pc", ("what", what));
    }

    /// <summary>"Watching for 5:00 PM" as Bolt says it: "OK, I'll remind you at 5:00 PM".</summary>
    public static string Natural(ToolCall call, string title)
    {
        if (call.Name != "add_watch" || !title.StartsWith("Watching for ")) return title;
        if (call.Arg("when") == "back" && call.Arg("do").Length == 0 && call.Arg("say") is { Length: > 0 } what)
            return $"OK, I'll remind you when you're back at this PC: {char.ToLowerInvariant(what[0])}{what[1..]}";
        if (call.Arg("when") == "time" && call.Arg("do") is { Length: > 0 } later && !later.Contains(" and ")) return $"OK, I'll {char.ToLowerInvariant(later[0])}{later[1..]} at {title["Watching for ".Length..]}";
        if (Watches.Every(call.Arg("on")) is not null && call.Arg("say") is { Length: > 0 } often)
            return title.Replace("Watching for ", "OK, I'll remind you ") + $": {char.ToLowerInvariant(often[0])}{often[1..]}";
        if (call.Arg("when") != "time" || call.Arg("do").Length > 0) return title.Replace("Watching for ", "OK, watching for ");
        bool next = TimeSpan.TryParse(call.Arg("at"), out var t) && t <= DateTime.Now.TimeOfDay && call.Arg("repeat") != "true" && call.Arg("on").Length == 0;
        string say = call.Arg("say");
        return title.Replace("Watching for ", say is "Your alarm" or "Time to wake up" ? "Alarm set for " : "OK, I'll remind you at ") + (next ? " tomorrow" : "")
             + (say is "" or "Your alarm" or "Time to wake up" or "Your reminder" ? "" : $": {char.ToLowerInvariant(say[0])}{say[1..]}");
    }
}
