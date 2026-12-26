using System.Globalization;
using System.Text.RegularExpressions;
using Bolt.Shell.Tools;

namespace Bolt.Shell.Core;

/// <summary>
/// "Text my wife I'm late", "WhatsApp Ravi saying …", "email Priya about the trip", "call mom": read on this PC, never by the AI.
/// Bolt only opens the message, written and ready; the user looks at it and presses Send. Numbers and addresses the user told Bolt
/// ("remember mom's number is …") live in Memory, encrypted, and are never part of what the AI is told.
/// </summary>
public static class Messages
{
    static readonly System.Collections.Concurrent.ConcurrentDictionary<string, Regex> Kept = new();
    static Regex Rx(string p) => Kept.GetOrAdd(p, x => new(x, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant));

    /// <summary>Facts the AI never gets: other people's numbers and addresses.</summary>
    static readonly Regex PrivateKey = new(@"\b(numbers?|phone|mobile|e-?mails?|mail id)$", RegexOptions.IgnoreCase);
    public static bool IsPrivate(Memory.Fact f) => PrivateKey.IsMatch(f.Key) || Phone(f.Value) is not null || f.Value.Contains('@');

    static readonly Regex KeepOut = new(@"\b(whats ?app|text|sms|messages?|e-?mails?|number|call|note|notes|type|write|remember|forget|password|clipboard|copied|copy" +
        @"|calendar|schedule|agenda|meetings?|appointments?|events?|notifications?|alerts?)\b", RegexOptions.IgnoreCase);

    /// <summary>
    /// The AI gets the last requests and answers with a follow-up. These it never sees: messages, notes, the clipboard, and what Bolt read out
    /// from the calendar or notifications ("good morning" does so too).
    /// </summary>
    public static bool StaysHere(string said) => KeepOut.IsMatch(said) || Care.Needed(said)
        || OwnRequests.For(said, DateTime.Now)?.Name is "calendar" or "my_day" or "read_notifications" or "read_notes" or "read_clipboard" or "add_event" or "write_message" or "call_number" or "save_contact";

    /// <summary>What the log may keep: never the words of a message, or a number.</summary>
    public static string ForLog(string heard) => Care.Needed(heard) ? "(something private)" : !Show && (Save(heard) ?? Write(heard) ?? Call(heard)) is { } c ? $"({c.Name}, {heard.Length} characters)" : heard;
    public static bool IsPersonal(ToolCall c) => !Show && c.Name is ("write_message" or "save_contact" or "call_number");
    /// <summary>"Mom's number is 98450 12345" → "Mom's number is …".</summary>
    public static string Masked(string said) => Show ? said : Regex.Replace(said, @"\+?\d[\d ]{6,}\d|\S+@\S+", "…");
    /// <summary>The typed tests read their answers from the log.</summary>
    public static volatile bool Show;

    // ------------------------------------------------------------------ who and what

    /// <summary>Words after "text", "message", "call"… that aren't a person ("text size", "message box", "call it a day").</summary>
    static readonly Regex NotAPerson = new(@"^(?:me|myself|it|this|that|these|those|the|a|an|is|are|was|on|off|in|from|size|box|editor|colou?r|app|apps|web|desktop|settings?|notifications?|history|center|centre|window|chrome|google|to|for|and|or|of|about|with|when|if|what|who|how|why|my|your|bolt|siri|there|everyone|everybody|all|every|some|any|please|now|today|tomorrow|message|messages|text|mail|email|call|calls|quality|files?|bigger|smaller|bold|he|him|his|she|her|they|them|their|us|we|you|link|back|storage|received|address|merge|sounds?|cent(?:er|re)|log|number|numbers|someone|somebody|anyone|anybody|nobody|people|group|again|later|waiting|recording|recorder|forwarding|charging|charger|screen|battery|number|logs?|not|no|yes|up|out)$", RegexOptions.IgnoreCase);
    static readonly Regex Family = new(@"^(?:mom|mum|mummy|mommy|mother|mama|amma|maa|ma|dad|daddy|papa|appa|father|wife|husband|brother|sister|bro|sis|son|daughter|uncle|aunt|aunty|auntie|grandma|grandpa|grandmother|grandfather|boss|manager|friend|girlfriend|boyfriend|teacher|doctor|landlord|neighbou?r|roommate|cousin|home|office)$", RegexOptions.IgnoreCase);

    /// <summary>"wife" → "your wife"; "mom" and "Ravi" stay.</summary>
    public static string Shown(string to) => Family.IsMatch(to) && !Rx("^(?:mom|mum|mummy|mommy|mama|amma|maa|ma|dad|daddy|papa|appa|home|office)$").IsMatch(to) ? "your " + to : to;

    const string Name = @"[\p{L}][\p{L}'-]*";
    const string App = @"(?<app>whats ?app|e-?mail|mail|text|sms|message|msg)";

    static string Polite(string raw) =>
        Rx(@"^\W*((hey|hi|okay|ok) )?(bolt\W+)?((please|so|and|can you|could you|will you|would you|i want to|i need to|bolt)\W+)*").Replace(raw.Replace('’', '\'').Trim(), "").TrimEnd('.', ' ', ',');

    /// <summary>"Dr. Sharma" → "Dr Sharma": a full stop there doesn't end anything.</summary>
    static string Titles(string s) => Rx(@"\b(dr|mr|mrs|ms|prof)\. ").Replace(s, "$1 ");

    static bool Tells(string to, string text)
    {
        string who = Rx("^my ").Replace(to, "");
        bool known = Family.IsMatch(who) || Family.IsMatch(to) || NumberOf(who) is not null;
        return (known || char.IsUpper(who[0]) && !NotAPerson.IsMatch(who))
            && Rx(@"^(?:that )?(?:i|i'm|i'll|i've|i'd|we|we're|we'll|we've|dinner|lunch|happy|good (?:morning|night|luck)|congratulations|thanks|thank you|sorry|hi|hello)\b").IsMatch(text)
            && !Rx(@"\?$").IsMatch(text);
    }

    /// <summary>The message in this sentence as a write_message call; with no "text" when the user hasn't said what to write yet.</summary>
    public static ToolCall? Write(string raw)
    {
        string s = Titles(Polite(raw)), app = "", rest = "", about = "";
        // "…and then set a timer" is another thing to do, not part of the message
        if (Rx(@"\band then (?:please )?(?:open|close|set|play|start|stop|turn|remind|call|show|search|text|message|email|tell)\b").IsMatch(s)) return null;
        bool sure = true;                               // the sentence itself says this is somebody
        var m = Rx($@"^(?:send|write|draft|compose|type|shoot|drop)(?: out)? (?:an? |the )?(?:new |quick |short )?{App}(?: (?:message|msg|text))? to (?<rest>.+)$").Match(s);
        if (!m.Success) m = Rx($@"^(?:send|write|shoot|drop) (?<to>my {Name}|{Name}(?: (?!an? ){Name})?) (?:an? )?(?:new |quick |short )?{App}(?: (?:message|msg|text))?(?<rest> .+)?$").Match(s);
        if (!m.Success) m = Rx($@"^tell (?<to>my {Name}|{Name}) (?:on|over|via|through|in) {App}(?<rest> .+)$").Match(s);
        if (!m.Success) m = Rx($@"^reply (?:back )?to (?<rest>.+)$").Match(s);
        if (!m.Success) (m, sure) = (Rx($@"^{App} (?<rest>.+)$").Match(s), false);
        if (m.Success)
        {
            app = m.Groups["app"].Value;
            rest = (m.Groups["to"].Value + " " + m.Groups["rest"].Value.Trim()).Trim();
        }
        else if (Rx($@"^tell (?<to>my {Name}|{Name}) (?:that )?(?<text>.+?) (?:on|over|via|through) whats ?app$").Match(s) is { Success: true } t)
            (app, rest) = ("whatsapp", $"{t.Groups["to"].Value} saying {t.Groups["text"].Value}");
        // "tell Ravi I'm late", "let mom know we've landed": no app was named, so the words must sound like something one person tells another
        else if (Rx($@"^(?:tell (?<to>my {Name}|{Name})|let (?<to>my {Name}|{Name}) know),? (?<text>.+)$").Match(s) is { Success: true } say && Tells(say.Groups["to"].Value, say.Groups["text"].Value))
            (app, rest) = ("whatsapp", $"{say.Groups["to"].Value} saying {Rx(@"^that ").Replace(say.Groups["text"].Value, "")}");
        else return null;

        app = Rx("mail").IsMatch(app) ? "email" : "whatsapp";
        string first = rest;
        if (Person(ref rest) is not { } to) return null;
        // "message received", "mail merge": speech to text writes names with a capital, so anything else must be family or somebody Bolt knows
        if (!sure && !char.IsUpper(first[0]) && !Family.IsMatch(to) && NumberOf(to) is null && MailOf(to) is null
            && !Rx(@"^(?:saying|that|about|to say)\b").IsMatch(rest.TrimStart(',', ' '))) return null;
        rest = rest.TrimStart(',', ':', ' ');
        if (Rx(@"^(?:about|regarding|with (?:the )?subject) (?<a>.+?)(?:,? (?:saying|and say|that says) (?<t>.+))?$").Match(rest) is { Success: true } ab && (app == "email" || ab.Groups["t"].Success))
            (about, rest) = (ab.Groups["a"].Value, ab.Groups["t"].Value);
        rest = Rx(@"^(?:saying|that says|which says|to say|and say|and tell (?:him|her|them)|telling (?:him|her|them)|with the (?:message|text)|that)\b(?: that\b)?[:, ]*").Replace(rest, "").Trim();
        if (rest.Length == 0 && Rx(@"\b(?:size|colou?r|settings?)\b").IsMatch(s)) return null;
        return new("write_message", ("via", app), ("to", to), ("text", Sentence(rest)), ("about", Sentence(about)));
    }

    /// <summary>"Call mom", "phone my brother", "dial 98450 12345".</summary>
    public static ToolCall? Call(string raw)
    {
        string s = Titles(Polite(raw));
        if (Rx(@"^(?:call|phone|ring|dial|get)(?: me)? (?:an? |the |for an? )?(?<w>ambulance|police|cops|fire brigade|fire department|fire service|emergency(?: services?)?|911|112|999|100|101|108)$").Match(s) is { Success: true } em)
            return new("call_number", ("to", em.Groups["w"].Value), ("emergency", "true"));
        var m = Rx($@"^(?:(?:make|place|start) (?:a |an )?(?:phone |voice )?call to|give(?= .+ (?:a call|a ring)$)|call up|call|phone|dial|ring) (?<to>.+?)(?: (?:a call|a ring|now|right now))*(?: (?:on|from) (?:my |the |his |her )?(?:phone|mobile|cell))?$").Match(s);
        if (!m.Success) return null;
        string rest = m.Groups["to"].Value;
        if (Phone(rest) is { } n) return new("call_number", ("to", n));
        // "phone charging": only "call" is safe with a name written small, as people type it on the phone page
        bool small = !Rx(@"^(?:call|give|make|place|start)\b").IsMatch(s) && !char.IsUpper(rest[0]);
        return Person(ref rest) is { } to && rest.Length == 0 && (!small || Family.IsMatch(to) || NumberOf(to) is not null) ? new("call_number", ("to", to)) : null;
    }

    /// <summary>Takes the person off the front of "my wife I'm late", "Ravi Kumar saying …"; null when it isn't somebody.</summary>
    static string? Person(ref string rest)
    {
        // somebody Bolt knows, by their whole name
        string all = rest;
        var known = Memory.Facts().Where(IsPrivate).Select(f => Who(f.Key)).Where(k => k.Length > 0).Distinct()
            .OrderByDescending(k => k.Length).FirstOrDefault(k => Rx($@"^(?:my )?{Regex.Escape(k)}\b").IsMatch(all));
        var m = known is not null ? Rx($@"^(?:my )?(?<to>{Regex.Escape(known)})\b").Match(rest) : Rx($@"^my (?<to>{Name})").Match(rest);
        if (!m.Success)
        {
            m = Rx($@"^(?<to>{Name})").Match(rest);
            // "Ravi Kumar I'm late": names keep their capitals, "I'm" and the first word of the message may have one too
            if (m.Success && Regex.Match(rest, $@"^\p{{Lu}}[\p{{L}}'-]*(?: (?!I\b|I'|Hi\b|Hey\b|Hello\b|Can\b|Are\b|The\b|We\b|What\b|When\b|Where\b|Please\b|Happy\b|Good\b|Sorry\b|Ok)\p{{Lu}}\p{{Ll}}[\p{{L}}'-]*){{1,2}}(?= (?:saying|that|about|to|I\b|I')|$)") is { Success: true } full) 
            {
                string two = full.Value;
                rest = rest[two.Length..].Trim();
                return NotAPerson.IsMatch(two.Split(' ')[0]) ? null : two;
            }
        }
        if (Rx($@"^(?<to>{Name}'s (?<f>{Name}))").Match(rest) is { Success: true } of && Family.IsMatch(of.Groups["f"].Value)) m = of;       // "John's brother"
        if (!m.Success) return null;
        string to = m.Groups["to"].Value;
        if (NotAPerson.IsMatch(to) || (rest.StartsWith("my ", StringComparison.OrdinalIgnoreCase) && known is null && !Family.IsMatch(to))) return null;
        rest = rest[m.Length..].Trim();
        return Family.IsMatch(to) ? to.ToLowerInvariant() : char.ToUpperInvariant(to[0]) + to[1..];
    }

    static string Sentence(string t) => t.Length == 0 ? "" : char.ToUpperInvariant(t[0]) + t[1..];

    // ------------------------------------------------------------------ numbers and addresses

    /// <summary>"mom's number" → "mom", "ravi kumar's email" → "ravi kumar".</summary>
    static string Who(string key) => Rx(@"(?:'s|s'|s)? (?:(?:phone|mobile|cell|whatsapp|contact) )?(?:numbers?|phone|mobile|e-?mail(?: address| id)?|mail id)$").Match(key) is { Success: true } m ? key[..m.Index].Trim() : "";

    static string? Find(string to, bool mail)
    {
        string who = Regex.Replace(to.ToLowerInvariant(), "^my ", "").Trim();
        string bare = Regex.Replace(who, "'?s$", "");
        return Memory.Facts().FirstOrDefault(f => Who(f.Key) is { Length: > 0 } k && (k == who || k == bare) && (mail ? f.Value.Contains('@') : Phone(f.Value) is not null))?.Value;
    }

    public static string? NumberOf(string to) => Phone(to) ?? (Find(to, false) is { } v ? Phone(v) : null);
    public static string? MailOf(string to) => to.Contains('@') ? to : Find(to, true);

    /// <summary>"98450 12345", "nine eight four five zero double one…", "+91 98450-12345" → digits, with "+" if it was said; null when it isn't a whole number.</summary>
    public static string? Phone(string said)
    {
        string s = OwnAnswers.Digits(said.ToLowerInvariant().Trim().TrimEnd('.', '!', '?'));
        s = Rx(@"\b(?:oh|o)\b").Replace(s, "0");
        s = Rx(@"\b(double|triple) (\d)").Replace(s, m => new string(m.Groups[2].Value[0], m.Groups[1].Value.StartsWith("d", StringComparison.OrdinalIgnoreCase) ? 2 : 3));
        bool plus = Rx(@"^(?:\+|plus )").IsMatch(s);
        s = Rx("^plus ").Replace(s, "");
        if (!Regex.IsMatch(s, @"^[\d\s+().,-]+$")) return null;
        string d = Regex.Replace(s, @"\D", "");
        return d.Length is >= 8 and <= 15 ? (plus ? "+" : "") + d : null;
    }

    /// <summary>"priya at example dot com" → "priya@example.com".</summary>
    public static string? Mail(string said)
    {
        string s = Rx(@"\s+at(?: the rate(?: of)?)?\s+").Replace(said.Trim().TrimEnd('.', '!', '?'), "@");
        s = Rx(@"\s+(?:dot|point)\s+").Replace(s, ".");
        s = Rx(@"\s+underscore\s+").Replace(s, "_");
        s = Rx(@"\s+(?:dash|hyphen)\s+").Replace(s, "-").Replace(" ", "").ToLowerInvariant();
        return Regex.IsMatch(s, @"^[a-z0-9._%+-]+@[a-z0-9-]+(\.[a-z0-9-]+)*\.[a-z]{2,}$") ? s : null;
    }

    /// <summary>"Remember mom's number is …", "save Priya's email as …".</summary>
    public static ToolCall? Save(string raw)
    {
        var m = Rx(@"^(?:remember|save|store|note)(?: that)? (?:my )?(?<who>[\p{L}][\p{L} '-]{0,30}?)(?:'s|s')? (?:(?:phone|mobile|cell|whatsapp|contact) )?(?<k>number|e-?mail)(?: address| id)? (?:is|as|to be) (?<v>.+)$").Match(Polite(raw));
        if (!m.Success || Rx(@"^(?:the|a|this|that|my|account|card|bank|pin|flight|train|ticket|order|room|house|seat|roll|phone|mobile|contact|registration|passport|licen[cs]e)\b").IsMatch(m.Groups["who"].Value)) return null;
        string who = m.Groups["who"].Value.ToLowerInvariant();
        if (who.EndsWith('s') && Family.IsMatch(who[..^1])) who = who[..^1];          // "moms number", as speech to text often writes it
        return new("save_contact", ("who", who), ("kind", m.Groups["k"].Value.StartsWith("n", StringComparison.OrdinalIgnoreCase) ? "number" : "email"), ("value", m.Groups["v"].Value));
    }

    static readonly Dictionary<string, string> Codes = new()
    {
        ["IN"] = "91", ["US"] = "1", ["CA"] = "1", ["GB"] = "44", ["IE"] = "353", ["AU"] = "61", ["NZ"] = "64", ["PK"] = "92", ["BD"] = "880", ["LK"] = "94", ["NP"] = "977",
        ["AE"] = "971", ["SA"] = "966", ["QA"] = "974", ["KW"] = "965", ["OM"] = "968", ["BH"] = "973", ["SG"] = "65", ["MY"] = "60", ["ID"] = "62", ["PH"] = "63", ["TH"] = "66", ["VN"] = "84",
        ["JP"] = "81", ["KR"] = "82", ["CN"] = "86", ["HK"] = "852", ["DE"] = "49", ["FR"] = "33", ["ES"] = "34", ["NL"] = "31", ["BE"] = "32", ["CH"] = "41", ["AT"] = "43", ["PT"] = "351",
        ["SE"] = "46", ["NO"] = "47", ["DK"] = "45", ["FI"] = "358", ["PL"] = "48", ["CZ"] = "420", ["GR"] = "30", ["TR"] = "90", ["ZA"] = "27", ["NG"] = "234", ["KE"] = "254", ["EG"] = "20",
        ["BR"] = "55", ["MX"] = "52", ["AR"] = "54", ["CO"] = "57", ["CL"] = "56",
    };

    /// <summary>The number as WhatsApp wants it: digits with the country code, taken from Windows' region when it wasn't said; null when that isn't known.</summary>
    public static string? International(string number, string? region = null)
    {
        if (number.StartsWith('+')) return number[1..];
        if (number.StartsWith("00")) return number[2..];
        string n = number.TrimStart('0');
        if (!Codes.TryGetValue(region ?? RegionInfo.CurrentRegion.TwoLetterISORegionName, out var code)) return null;
        return n.Length > 10 && n.StartsWith(code) ? n : code + n;
    }

    public static string Emergency(string? region = null) => (region ?? RegionInfo.CurrentRegion.TwoLetterISORegionName) switch
    {
        "US" or "CA" or "MX" => "911", "GB" or "MY" or "SG" => "999", "AU" => "000", "NZ" => "111", "JP" => "119 or 110", _ => "112",
    };

    /// <summary>"98450 12345": in groups, so it can be checked by eye and ear.</summary>
    public static string Spaced(string number)
    {
        string plus = number.StartsWith('+') ? "+" : "", d = number.TrimStart('+');
        return d.Length == 10 ? $"{plus}{d[..5]} {d[5..]}" : plus + Regex.Replace(d, @"(\d{3,4})(?=\d{3})", "$1 ").Trim();
    }
}
