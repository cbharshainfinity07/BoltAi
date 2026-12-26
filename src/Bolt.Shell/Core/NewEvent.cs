using System.Collections.Concurrent;
using System.Globalization;
using System.Text.RegularExpressions;
using Bolt.Shell.Sense;
using Bolt.Shell.Tools;

namespace Bolt.Shell.Core;

/// <summary>
/// "Add a meeting with Ravi tomorrow at 5", "schedule a call with the team on Friday from 3 to 4 pm", "put Mom's birthday on my calendar on
/// 12 March". Bolt opens the calendar's own "new event" page filled in; the user presses Save, so nothing is ever added unseen.
/// </summary>
public static class NewEvent
{
    static readonly ConcurrentDictionary<string, Regex> Kept = new();
    static Regex Rx(string p) => Kept.GetOrAdd(p, x => new(x, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant));

    const string Kind = @"(?:(?:team|video|zoom|phone|business|family|doctor'?s?|dentist'?s?|new) )*(?:event|meeting|appointment|call|class|lunch|dinner|breakfast|interview|party|birthday|lesson|session)(?! (?:cards?|cakes?|gifts?|presents?|invitations?|invites?|speech|songs?|videos?|plan|plans|poster|wish|message|outfit|menu|recipe))";
    const string OnIt = @"(?:to|in|into|on|onto) (?:my |the )?(?:(?:google|outlook) )?(?:calendar|schedule|agenda|diary)";

    /// <summary>The event in this sentence as an add_event call, or null when it isn't one or no day or time was said.</summary>
    public static ToolCall? For(string s, DateTime now)
    {
        bool named = Rx($@"\b{OnIt}\b").IsMatch(s);
        var m = Rx($@"^(?:add|create|make|schedule|set up|plan|put|arrange|enter|new|book(?= (?:me )?(?:a |the )?(?:meeting|call)\b))(?: me)? (?<what>.+)$").Match(s);
        if (!m.Success || Rx(@"\b(?:reminder|alarm|timer|list|folder|file|note|notes|playlist|shortcut|document|every|each|daily|weekly|monthly)\b").IsMatch(s)) return null;
        string rest = Rx($@"\s*\b{OnIt}\b\s*").Replace(m.Groups["what"].Value, " ").Trim();
        if (!named && !Rx($@"^(?:an? |the |my |another )?{Kind}\b").IsMatch(rest)) return null;

        int minutes = 60;
        if (Rx(@"\bfor (?<n>\d{1,3}|an?|half an|one) (?<u>minutes?|mins?|hours?)(?<h> and a half)?\b").Match(rest) is { Success: true } lasts)
        {
            string n = lasts.Groups["n"].Value.ToLowerInvariant();
            bool hours = lasts.Groups["u"].Value.StartsWith("h", StringComparison.OrdinalIgnoreCase);
            minutes = n == "half an" ? 30 : (int.TryParse(n, out int k) ? k : 1) * (hours ? 60 : 1) + (lasts.Groups["h"].Success ? 30 : 0);
            rest = Squeeze(rest.Remove(lasts.Index, lasts.Length));
        }
        else if (Rx(@"\bfrom (?<a>\d{1,2}(?::[0-5]\d)?) ?(?<ap>am|pm)? ?(?:to|till|until|-) ?(?<b>\d{1,2}(?::[0-5]\d)?) ?(?<bp>am|pm)?\b").Match(rest) is { Success: true } span)
        {
            string bp = span.Groups["bp"].Value, ap = span.Groups["ap"].Success ? span.Groups["ap"].Value : bp;
            TimeSpan a = Clock(span.Groups["a"].Value, ap), b = Clock(span.Groups["b"].Value, bp.Length > 0 ? bp : ap);
            if (b < a && !span.Groups["ap"].Success && ap.Length > 0) { ap = "am"; a = Clock(span.Groups["a"].Value, ap); }     // "from 11 to 1 pm"
            if (b < a) b += TimeSpan.FromHours(12);
            minutes = (int)(b - a).TotalMinutes;
            rest = Squeeze(rest.Remove(span.Index, span.Length).Insert(span.Index, $"at {span.Groups["a"].Value} {ap}".Trim()));
        }
        if (minutes is < 5 or > 24 * 60) minutes = 60;

        // the words that say when are the longest run that a reminder would understand; the others are the title
        var words = rest.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (words.Length > 24) return null;
        for (int length = Math.Min(words.Length - 1, 10); length > 0; length--)
            for (int at = words.Length - length; at >= 0; at--)
            {
                string when = string.Join(' ', words[at..(at + length)]);
                if (!Rx(@"\d|\b(?:today|tomorrow|tonight|noon|midday|midnight|morning|afternoon|evening|week|day)\b").IsMatch(when) && !Rx(@"day$").IsMatch(when)) continue;
                if (Due(when, now) is not var (day, time)) continue;
                string title = Title(string.Join(' ', words[..at].Concat(words[(at + length)..])));
                if (title.Length == 0 || Rx(@"\d{1,2} ?(?:am|pm)\b").IsMatch(title)) return null;
                return new("add_event", ("title", title), ("date", day.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)), ("time", time is { } t ? t.ToString(@"hh\:mm") : ""), ("minutes", minutes.ToString(CultureInfo.InvariantCulture)));
            }
        return null;
    }

    static TimeSpan Clock(string t, string part)
    {
        var p = t.Split(':');
        int h = int.Parse(p[0]) % 24, min = p.Length > 1 ? int.Parse(p[1]) : 0;
        if (part.Equals("pm", StringComparison.OrdinalIgnoreCase) && h < 12) h += 12;
        if (part.Equals("am", StringComparison.OrdinalIgnoreCase) && h == 12) h = 0;
        return new TimeSpan(h, min, 0);
    }

    static string Squeeze(string s) => Rx(@"\s+").Replace(s, " ").Trim();

    /// <summary>The day, and the time if one was said ("on Friday" alone makes a whole-day event).</summary>
    static (DateTime Day, TimeSpan? Time)? Due(string when, DateTime now)
    {
        if (OwnRequests.Whole(Rx(@"^for ").Replace(when, ""), now) is { } only) return (only, null);
        if (OwnRequests.For($"remind me {when} to x", now) is not { Name: "add_watch" } r || r.Arg("say") is not ("x" or "X") || !TimeSpan.TryParse(r.Arg("at"), out var t)) return null;
        string on = r.Arg("on");
        var day = Watches.Day(on) ?? (on == "tomorrow" || Rx(@"\btomorrow\b").IsMatch(when) ? now.Date.AddDays(1) : now.Date);
        if (on.Length > 0 && Watches.Day(on) is null) return null;
        if (day == now.Date && t <= now.TimeOfDay) day = day.AddDays(1);
        return (day, t);
    }

    /// <summary>"a meeting with ravi" → "Meeting with ravi"; "an event called standup" → "Standup".</summary>
    static string Title(string s)
    {
        s = Rx(@"^(?:an? |the |my |another )").Replace(Squeeze(s), "");
        if (Rx(@"^(?:new )?(?:event|appointment|meeting|call|class|session) (?:called|named|titled|for|about) (?<t>.+)$").Match(s) is { Success: true } t && Rx(@"called|named|titled|^(?:new )?event").IsMatch(s)) s = t.Groups["t"].Value;
        s = Rx(@"^new |\s+(?:at|on|for|from|by|in)$").Replace(s, "").Trim(' ', ',', '.');
        return s.Length == 0 ? "" : char.ToUpperInvariant(s[0]) + s[1..];
    }

    /// <summary>The calendar's own page for a new event, filled in. Times are the user's own clock.</summary>
    public static string Url(string title, DateTime day, TimeSpan? time, int minutes, bool outlook)
    {
        string Q(string t) => Uri.EscapeDataString(t);
        var from = day.Date + (time ?? TimeSpan.Zero);
        var to = time is null ? from.AddDays(1) : from.AddMinutes(minutes);
        string F(DateTime d, string f) => d.ToString(f, CultureInfo.InvariantCulture);
        if (outlook)
            return $"https://outlook.live.com/calendar/0/deeplink/compose?path=/calendar/action/compose&rru=addevent&subject={Q(title)}&startdt={Q(F(from, "yyyy-MM-ddTHH:mm:ss"))}&enddt={Q(F(to, "yyyy-MM-ddTHH:mm:ss"))}{(time is null ? "&allday=true" : "")}";
        string f = time is null ? "yyyyMMdd" : "yyyyMMddTHHmmss";
        return $"https://calendar.google.com/calendar/render?action=TEMPLATE&text={Q(title)}&dates={F(from, f)}/{F(to, f)}";
    }
}
