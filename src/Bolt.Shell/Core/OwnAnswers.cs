using System.Globalization;
using System.IO;
using System.Text.RegularExpressions;
using Windows.System.Power;

namespace Bolt.Shell.Core;

/// <summary>
/// Everyday questions Bolt answers by itself: at once, without internet or a key, and without using up the free AI limit (about 34 AI
/// steps a day per key, 2026-12-23). Only when the whole sentence fits; anything else goes on to the AI.
/// </summary>
public static class OwnAnswers
{
    const string Num = @"-?\d+(?:\.\d+)?";
    static readonly System.Collections.Concurrent.ConcurrentDictionary<string, Regex> Kept = new();
    static Regex Rx(string p) => Kept.GetOrAdd(p, x => new(x, RegexOptions.CultureInvariant));

    public static string? For(string raw)
    {
        raw = VoiceCommands.PlainDigits(raw);
        string s = Rx(@"^\W*((hey|hi|okay|ok) )?(bolt\W+)?((please|so|and|can you tell me|could you tell me|tell me|do you know)\W+)*").Replace(raw.ToLowerInvariant().Replace('’', '\''), "");
        s = Digits(Rx(@"(?<=\d),(?=\d{2,3}\b)").Replace(s, "").TrimEnd('.', '!', '?', ' '));
        s = Rx(@"(?<!from) (please|for me|right now|now|at the moment|currently)$").Replace(s, "");
        return Sum(s) ?? Convert(s) ?? Day(s) ?? Until(s) ?? Moon.For(s, DateTime.Now) ?? Battery(s) ?? Space(s) ?? Chat(s);
    }

    /// <summary>What the user told Bolt about themselves: "what's my name", "where do I live", "what's my favourite team". It stays on this PC.</summary>
    public static string? Known(string raw)
    {
        string s = Rx(@"^\W*((hey|hi|okay|ok) )?(bolt\W+)?((please|can you tell me|could you tell me|tell me|do you know|do you remember)\W+)*").Replace(raw.ToLowerInvariant().Replace('’', '\''), "").TrimEnd('.', '!', '?', ' ');
        if (Rx(@"^(where am i|where do i live|where i live|what city am i in|which city am i in|what's my (city|location)|what is my (city|location)|my (city|location))( right now| now)?$").IsMatch(s))
            return Memory.City() is { Length: > 0 } c ? $"You told me you're in {c}" : null;
        if (Later.Birthday(s, () => Memory.Facts().FirstOrDefault(f => Rx(@"^(birth ?day|date of birth|birth ?date|dob)$").IsMatch(f.Key))?.Value, DateTime.Today) is { } born) return born;
        if (Rx(@"^(who am i|what am i called)$").IsMatch(s)) s = "what is my name";
        var m = Rx(@"^(?:what's|what is|who's|who is|when's|when is|what was) my (.{2,40})$|^my (.{2,40})$").Match(s);
        if (!m.Success) m = Rx(@"^(?:what's|what is) (?:the )?(.{2,30}'?s (?:phone |mobile |whatsapp )?(?:number|email))(?: address)?$").Match(s);
        string key = (m.Groups[1].Value + m.Groups[2].Value).Trim();
        if (Rx(@"^(.+?)(?:'s|s'|s)? (?:phone |mobile |whatsapp )?(number|email)$").Match(key) is { Success: true } pn && (pn.Groups[2].Value == "email" ? Messages.MailOf(pn.Groups[1].Value) : Messages.NumberOf(pn.Groups[1].Value) is { } num ? Messages.Spaced(num) : null) is { } reach)
            return $"{char.ToUpperInvariant(pn.Groups[1].Value[0])}{pn.Groups[1].Value[1..]}'s {pn.Groups[2].Value} is {reach}";
        var fact = key.Length == 0 ? null : Memory.Facts().FirstOrDefault(f => f.Key.Equals(key, StringComparison.OrdinalIgnoreCase));
        return fact is null ? null : $"Your {fact.Key} is {fact.Value}";
    }

    // ------------------------------------------------------------------ numbers in words

    static readonly string[] Small = ["zero", "one", "two", "three", "four", "five", "six", "seven", "eight", "nine", "ten", "eleven", "twelve", "thirteen",
        "fourteen", "fifteen", "sixteen", "seventeen", "eighteen", "nineteen"];
    static readonly string[] Tens = ["", "", "twenty", "thirty", "forty", "fifty", "sixty", "seventy", "eighty", "ninety"];

    /// <summary>"twenty five times four" → "25 times 4". Speech to text mostly writes digits already.</summary>
    internal static string Digits(string s)
    {
        s = Rx($@"\b({string.Join("|", Tens.Skip(2))})[ -]({string.Join("|", Small.Skip(1).Take(9))})\b").Replace(s, m => $"{Array.IndexOf(Tens, m.Groups[1].Value) * 10 + Array.IndexOf(Small, m.Groups[2].Value)}");
        s = Rx($@"\b({string.Join("|", Tens.Skip(2))})\b").Replace(s, m => $"{Array.IndexOf(Tens, m.Value) * 10}");
        s = Rx($@"\b({string.Join("|", Small)})\b").Replace(s, m => $"{Array.IndexOf(Small, m.Value)}");
        s = Rx($@"\ban? (?=({Scale})\b)").Replace(s, "1 ");
        s = Rx(@"\b(\d+) point (\d(?: \d)*)\b").Replace(s, m => $"{m.Groups[1].Value}.{m.Groups[2].Value.Replace(" ", "")}");
        return Rx($@"\b\d+(?:\.\d+)? (?:{Scale})\b(?: (?:and )?\d+(?: (?:{Scale})\b)?| (?:{Scale})\b)*").Replace(s, m => Whole(m.Value) ?? m.Value);
    }

    const string Scale = "hundred|thousand|lakhs?|crores?|million|billion";

    /// <summary>"4 thousand 2 hundred and 50" → "4250"; null when it isn't one number ("2 hundred 3 hundred").</summary>
    static string? Whole(string s)
    {
        decimal total = 0, now = 0, last = decimal.MaxValue;
        bool fresh = true;                              // a new part may start with any number
        foreach (var w in s.Split(' '))
        {
            if (w == "and") continue;
            if (decimal.TryParse(w, NumberStyles.Number, CultureInfo.InvariantCulture, out var n))
            {
                if (!fresh && (now % 100 != 0 || now == 0 || n >= 100)) return null;
                now += n; fresh = false;
                continue;
            }
            if (w == "hundred")
            {
                if (now is 0 or >= 100) return null;
                now *= 100;
                continue;
            }
            decimal by = w[0] switch { 't' => 1_000, 'l' => 100_000, 'c' => 10_000_000, 'm' => 1_000_000, _ => 1_000_000_000 };
            if (by >= last || now == 0) return null;
            total += now * by; now = 0; last = by; fresh = true;
        }
        return now >= last ? null : (total + now).ToString("0.######", CultureInfo.InvariantCulture);
    }

    static double N(string s) => double.Parse(s, CultureInfo.InvariantCulture);
    static string Say(double v, int digits = 2) => Math.Round(v, digits).ToString("#,0.######", CultureInfo.InvariantCulture);

    // ------------------------------------------------------------------ sums

    static string? Sum(string s)
    {
        s = Rx(@"^(what is|what's|whats|how much is|calculate|work out|solve) ").Replace(s, "");
        if (Rx($@"^({Num}) ?(%|percent|per cent) of ({Num})$").Match(s) is { Success: true } p)
            return $"{p.Groups[1].Value}% of {Say(N(p.Groups[3].Value))} is {Say(N(p.Groups[1].Value) / 100 * N(p.Groups[3].Value))}";
        const string money = @"(?: ?(?:rupees?|dollars?|euros?|pounds?|rs|bucks))?";
        if (Rx($@"^(?:an? |the )?({Num}) ?(?:%|percent|per cent) tip (?:on|for|of) (?:a bill of |a |an )?({Num}){money}(?: bill)?$").Match(s) is { Success: true } tip)
            return $"{(tip.Groups[1].Value is "11" or "18" || tip.Groups[1].Value.StartsWith('8') ? "An" : "A")} {tip.Groups[1].Value}% tip on {Say(N(tip.Groups[2].Value))} is {Say(N(tip.Groups[1].Value) / 100 * N(tip.Groups[2].Value))}, so {Say(N(tip.Groups[2].Value) * (1 + N(tip.Groups[1].Value) / 100))} in all".Replace("An ", tip.Groups[1].Value is "8" or "11" or "18" ? "An " : "A ");
        if (Rx($@"^({Num}) ?(?:%|percent|per cent) (?:off|discount on)(?: of)? (?:a price of |a |an )?({Num}){money}$").Match(s) is { Success: true } off && N(off.Groups[1].Value) <= 100)
            return $"{off.Groups[1].Value}% off {Say(N(off.Groups[2].Value))} is {Say(N(off.Groups[2].Value) * (1 - N(off.Groups[1].Value) / 100))}, you save {Say(N(off.Groups[2].Value) * N(off.Groups[1].Value) / 100)}";
        if (Rx($@"^(?:the |a )?(?:good |right )?tip (?:on|for) (?:a bill of |a |an )?({Num}){money}(?: bill)?$").Match(s) is { Success: true } any)
            return $"10% on {Say(N(any.Groups[1].Value))} is {Say(N(any.Groups[1].Value) * 0.1)}, 15% is {Say(N(any.Groups[1].Value) * 0.15)}, 20% is {Say(N(any.Groups[1].Value) * 0.2)}";
        if (Rx($@"^(?:split|divide|share) (?:a bill of |the bill of |a )?({Num}){money}(?: bill)? (?:between|among|by|with|for) ({Num})(?: people| friends| of us| persons)?(?: with (?:an? )?({Num}) ?(?:%|percent|per cent) tip)?$").Match(s) is { Success: true } split && N(split.Groups[2].Value) >= 1)
            return $"That's {Say(N(split.Groups[1].Value) * (1 + (split.Groups[3].Success ? N(split.Groups[3].Value) / 100 : 0)) / N(split.Groups[2].Value))} each";
        if (Rx($@"^(?:the )?square root of ({Num})$").Match(s) is { Success: true } r && N(r.Groups[1].Value) >= 0)
            return $"The square root of {Say(N(r.Groups[1].Value))} is {Say(Math.Sqrt(N(r.Groups[1].Value)), 4)}";
        if (Rx($@"^({Num}) squared$").Match(s) is { Success: true } q)
            return $"{Say(N(q.Groups[1].Value))} squared is {Say(N(q.Groups[1].Value) * N(q.Groups[1].Value), 6)}";
        if (Rx($@"^({Num})(?: to the power(?: of)?| raised to(?: the power(?: of)?)?|\^| ?\^ ?) ?({Num})$|^({Num}) (cubed)$").Match(s) is { Success: true } pw)
        {
            bool cube = pw.Groups[4].Success;
            double b = N(pw.Groups[cube ? 3 : 1].Value), e = cube ? 3 : N(pw.Groups[2].Value), v = Math.Pow(b, e);
            if (Math.Abs(v) < 1e15 && double.IsFinite(v)) return $"{Say(b)} {(cube ? "cubed" : $"to the power of {Say(e)}")} is {Say(v, 6)}";
        }
        // "12 times 12", "2400 plus 40 divided by 2": multiplying and dividing first
        s = Rx(@"\b(multiplied by|times|into)\b|(?<=\d ?)[x×*](?= ?\d)").Replace(s, "*");
        s = Rx(@"\b(divided by|over)\b|÷").Replace(s, "/");
        s = Rx(@"\bplus\b").Replace(s, "+");
        s = Rx(@"\bminus\b|(?<=\d) ?[-−] ?(?=\d)").Replace(s, " - ");
        if (!Rx($@"^{Num}( ?[*/+] ?{Num}| +- +{Num})+$").IsMatch(s)) return null;
        var parts = Rx($@"(?<=\d) *([*/+]|- (?=.)) *").Split(s);
        var terms = new List<double> { N(parts[0]) };
        for (int i = 1; i + 1 < parts.Length; i += 2)
        {
            double v = N(parts[i + 1]);
            switch (parts[i].Trim())
            {
                case "*": terms[^1] *= v; break;
                case "/": if (v == 0) return "You can't divide by zero"; terms[^1] /= v; break;
                case "+": terms.Add(v); break;
                default: terms.Add(-v); break;
            }
        }
        double sum = terms.Sum();
        return double.IsFinite(sum) && Math.Abs(sum) < 1e15 ? $"That's {Say(sum, 4)}" : null;
    }

    // ------------------------------------------------------------------ units

    /// <summary>Name, how it's written, what one is in the group's base unit.</summary>
    static readonly (string Rx, string One, string Many, string Group, double Base)[] Units =
    [
        ("kilomet(?:er|re)s?|kms?", "kilometre", "kilometres", "length", 1000), ("met(?:er|re)s?", "metre", "metres", "length", 1),
        ("centimet(?:er|re)s?|cms?", "centimetre", "centimetres", "length", 0.01), ("millimet(?:er|re)s?|mms?", "millimetre", "millimetres", "length", 0.001),
        ("miles?", "mile", "miles", "length", 1609.344), ("yards?", "yard", "yards", "length", 0.9144),
        ("feet|foot|ft", "foot", "feet", "length", 0.3048), ("inch(?:es)?", "inch", "inches", "length", 0.0254),
        ("kilograms?|kilos?|kgs?", "kilogram", "kilograms", "weight", 1000), ("grams?", "gram", "grams", "weight", 1),
        ("pounds?|lbs?", "pound", "pounds", "weight", 453.59237), ("ounces?", "ounce", "ounces", "weight", 28.349523125),
        ("hours?", "hour", "hours", "time", 3600), ("minutes?", "minute", "minutes", "time", 60), ("seconds?", "second", "seconds", "time", 1),
        ("days?", "day", "days", "time", 86400), ("weeks?", "week", "weeks", "time", 604800),
    ];

    static string? Convert(string s)
    {
        s = Rx(@"\s+").Replace(Rx("°").Replace(s, " degrees "), " ");
        const string C = @"(?:degrees? )?(?:celsius|centigrade|c)", F = @"(?:degrees? )?(?:fahrenheit|f)";
        foreach (var (from, to, f, name) in new (string, string, Func<double, double>, string)[] { (C, F, c => c * 9 / 5 + 32, "°F"), (F, C, x => (x - 32) * 5 / 9, "°C") })
            if (Rx($@"^(?:convert |what is |what's |how much is )?({Num}) *{from} (?:in|to|into) {to}$").Match(s) is { Success: true } t)
                return $"{t.Groups[1].Value} {(name == "°F" ? "°C" : "°F")} is {Say(f(N(t.Groups[1].Value)), 1)} {name}";
        string any = string.Join("|", Units.Select(u => u.Rx));
        var m = Rx($@"^(?:convert |what is |what's |how much is )?({Num}|a|an) ?({any}) (?:in|to|into) ({any})$").Match(s);
        string amount, a, b;
        if (m.Success) (amount, a, b) = (m.Groups[1].Value, m.Groups[2].Value, m.Groups[3].Value);
        else if (Rx($@"^how many ({any}) (?:are |is )?(?:there )?in ({Num}|a|an) ?({any})$").Match(s) is { Success: true } h)
            (amount, a, b) = (h.Groups[2].Value, h.Groups[3].Value, h.Groups[1].Value);
        else return null;
        var x = Units.First(u => Rx($"^(?:{u.Rx})$").IsMatch(a)); var y = Units.First(u => Rx($"^(?:{u.Rx})$").IsMatch(b));
        if (x.Group != y.Group) return null;
        double n = amount is "a" or "an" ? 1 : N(amount), v = n * x.Base / y.Base;
        string Unit((string, string One, string Many, string, double) u, double k) => k == 1 ? u.One : u.Many;
        return $"{Say(n, 4)} {Unit(x, n)} is {Say(v, Math.Abs(v) < 1 ? 4 : 2)} {Unit(y, Math.Round(v, 2))}";
    }

    // ------------------------------------------------------------------ days

    static string? Day(string s)
    {
        var m = Rx(@"^(?:what is|what's|whats|what|which) (?:(?:the )?(date|day)(?: is it| will it be| is| was it| was)?|(day)) (tomorrow|yesterday|the day after tomorrow|day after tomorrow|the day before yesterday|(?:in|after) (\d{1,4}) (day|week)s?|(\d{1,4}) (day|week)s? (?:from now|from today|ago))$").Match(s);
        if (!m.Success) return null;
        string w = m.Groups[3].Value;
        int far = m.Groups[4].Success ? int.Parse(m.Groups[4].Value) * (m.Groups[5].Value == "week" ? 7 : 1)
            : m.Groups[6].Success ? int.Parse(m.Groups[6].Value) * (m.Groups[7].Value == "week" ? 7 : 1) * (w.EndsWith("ago") ? -1 : 1)
            : w switch { "tomorrow" => 1, "yesterday" => -1, "the day before yesterday" => -2, _ => 2 };
        var d = DateTime.Now.Date.AddDays(far);
        string date = d.ToString(d.Year == DateTime.Now.Year ? "dddd, d MMMM" : "dddd, d MMMM yyyy");
        return w is "tomorrow" ? $"Tomorrow is {date}" : w is "yesterday" ? $"Yesterday was {date}" : far > 0 ? $"That will be {date}" : $"That was {date}";
    }

    static readonly string[] Months = ["january", "february", "march", "april", "may", "june", "july", "august", "september", "october", "november", "december"];

    /// <summary>"How many days until Christmas", "how long till 15 August".</summary>
    static string? Until(string s)
    {
        string months = string.Join("|", Months);
        var m = Rx($@"^(?:how many days|how long) (?:is it |are there |are left |left )?(?:until|till|to|before) (?:(christmas|xmas|new year'?s?(?: day)?|valentine'?s?(?: day)?|halloween)|(?:the )?(\d{{1,2}})(?:st|nd|rd|th)?(?: of)? ({months})|({months}) (?:the )?(\d{{1,2}})(?:st|nd|rd|th)?)$").Match(s);
        bool asksDay = false;
        if (!m.Success)
        {
            m = Rx($@"^(?:what|which) day (?:of the week )?(?:is|was|does|will)(?: it on)? (?:(christmas|xmas|new year'?s?(?: day)?|valentine'?s?(?: day)?|halloween)|(?:the )?(\d{{1,2}})(?:st|nd|rd|th)?(?: of)? ({months})|({months}) (?:the )?(\d{{1,2}})(?:st|nd|rd|th)?)(?: (?:on|fall on|be|be on|this year|(?:in )?(?<y>(?:19|20)\d\d)))?$|^when(?:'s| is) (christmas|xmas|valentine'?s?(?: day)?|halloween)(?: this year)?$").Match(s);
            asksDay = true;
        }
        if (!m.Success) return null;
        string named = m.Groups[1].Value + (asksDay ? m.Groups[6].Value : "");
        var (day, month) = named switch
        {
            "christmas" or "xmas" => (25, 12), "halloween" => (31, 10),
            _ when named.StartsWith("new year") => (1, 1), _ when named.StartsWith("valentine") => (14, 2),
            _ => m.Groups[2].Success ? (int.Parse(m.Groups[2].Value), Array.IndexOf(Months, m.Groups[3].Value) + 1) : (int.Parse(m.Groups[5].Value), Array.IndexOf(Months, m.Groups[4].Value) + 1),
        };
        var today = DateTime.Now.Date;
        if (asksDay && (m.Groups["y"].Success || s.EndsWith("this year")))          // that year, also when it's over already
        {
            int y = m.Groups["y"].Success ? int.Parse(m.Groups["y"].Value) : today.Year;
            if (day < 1 || day > DateTime.DaysInMonth(y, month)) return null;
            var on = new DateTime(y, month, day);
            return $"{(on < today ? "It was on" : on == today ? "That's today," : "It's on")} {on:dddd, d MMMM yyyy}";
        }
        for (int y = today.Year; y <= today.Year + 8; y++)      // 29 February comes every four (or eight) years
            if (day >= 1 && day <= DateTime.DaysInMonth(y, month) && new DateTime(y, month, day) is var d && d >= today)
            {
                int n = (d - today).Days;
                if (asksDay) return n == 0 ? $"That's today, {d:dddd, d MMMM}" : $"It's on {d:dddd, d MMMM}{(d.Year == today.Year || n < 60 ? "" : $" {d.Year}")}";
                return n == 0 ? $"That's today, {d:d MMMM}" : n == 1 ? $"That's tomorrow, {d:d MMMM}" : $"{n} days, it's on {d:dddd, d MMMM}";
            }
        return null;
    }

    // ------------------------------------------------------------------ this PC

    static string? Battery(string s)
    {
        if (Rx(@"^(?:is|how(?:'s| is)|what(?:'s| is)|check) (?:my |the )?(?:laptop's |laptop )?battery(?:'s)? (?:healthy|health|ok|okay|good|fine|still good|in good (?:shape|health|condition)|worn(?: out)?|condition|wear)(?: like)?$|^(?:battery health|does my battery need (?:to be )?replac(?:ing|ed))$").IsMatch(s))
        {
            try
            {
                var r = Windows.Devices.Power.Battery.AggregateBattery.GetReport();
                if (r.DesignCapacityInMilliwattHours is not > 0 || r.FullChargeCapacityInMilliwattHours is not > 0) return PowerManager.BatteryStatus == BatteryStatus.NotPresent ? "This PC has no battery" : "This battery doesn't tell Windows how worn it is";
                int left = Math.Min(100, (int)Math.Round(100.0 * r.FullChargeCapacityInMilliwattHours.Value / r.DesignCapacityInMilliwattHours.Value));
                return $"{(left >= 80 ? "It's in good shape" : left >= 60 ? "It's getting old" : "It's quite worn, a new one would help")}: a full charge holds {left}% of what it did when it was new";
            }
            catch { return null; }
        }
        bool charging = Rx(@"^is (my |the |this )?(laptop|pc|computer|battery|it) (charging|plugged in)$").IsMatch(s);
        if (!charging && !Rx(@"^(how much|how many percent|how's|how is|what's|what is|what|check|show)( is| of)?( me)?( the| my)?( laptop's| laptop| pc's)? ?(battery|charge)( level| percentage| percent| status)?( is| do i have| have i got)?( left| remaining| at)?$|^battery( level| percentage| status| left)?$").IsMatch(s)) return null;
        try
        {
            if (PowerManager.BatteryStatus == BatteryStatus.NotPresent) return "This PC has no battery";
            int p = PowerManager.RemainingChargePercent;
            bool plugged = PowerManager.PowerSupplyStatus != PowerSupplyStatus.NotPresent, filling = PowerManager.BatteryStatus == BatteryStatus.Charging;
            if (charging) return filling ? $"Yes, it's charging, at {p}%" : plugged ? $"It's plugged in but not charging, at {p}%" : $"No, it's running on battery, at {p}%";
            return $"{p}% battery" + (filling ? ", and it's charging" : plugged ? ", plugged in" : "");
        }
        catch (Exception e) when (e is InvalidOperationException or System.Runtime.InteropServices.COMException) { return null; }
    }

    static string? Space(string s)
    {
        if (!Rx(@"^how much (free |empty )?(disk |hard disk |drive |storage )?(space|storage|room)( is| do i have| have i got)?( left| free| available| remaining)?( on)?( my| the| this)?( laptop| pc| computer| disk| drive| c drive)?$").IsMatch(s)) return null;
        try
        {
            var all = DriveInfo.GetDrives().Where(d => d.DriveType == DriveType.Fixed && d.IsReady).ToList();
            if (all.Count == 0) return null;
            string One(DriveInfo d) => $"{d.AvailableFreeSpace / 1_073_741_824} GB of {d.TotalSize / 1_073_741_824}";
            return all.Count == 1 ? $"{One(all[0])} GB is free" : string.Join(", ", all.Take(3).Select(d => $"{One(d)} GB is free on {d.Name[..1]}"));
        }
        catch (IOException) { return null; }
    }

    // ------------------------------------------------------------------ small things

    /// <summary>Whether Wi-Fi or Bluetooth is on; null if this PC has none.</summary>
    static bool? RadioOn(bool bluetooth)
    {
        try
        {
            var kind = bluetooth ? Windows.Devices.Radios.RadioKind.Bluetooth : Windows.Devices.Radios.RadioKind.WiFi;
            var all = Task.Run(async () => await Windows.Devices.Radios.Radio.GetRadiosAsync());
            return all.Wait(1500) && all.Result.Where(r => r.Kind == kind).ToList() is { Count: > 0 } mine ? mine.Any(r => r.State == Windows.Devices.Radios.RadioState.On) : null;
        }
        catch { return null; }
    }

    static string? Chat(string s)
    {
        if (Rx(@"^(?:(?:how do you|how do i|how to|how would you) )?spell (?:the word )?([a-z']{2,25})$|^how is ([a-z']{2,25}) spelled$").Match(s) is { Success: true } m)
            return string.Join(", ", (m.Groups[1].Value + m.Groups[2].Value).Where(char.IsLetter).Select(char.ToUpperInvariant));
        if (Rx(@"^(flip|toss) (a|the) coin$|^heads or tails$").IsMatch(s)) return Random.Shared.Next(2) == 0 ? "Heads" : "Tails";
        if (Rx(@"^(?:roll|throw) (?:(?<n>[2-6]) (?:dice|dices|die)|a pair of dice|the dice|dice)$").Match(s) is { Success: true } many)
        {
            var rolls = Enumerable.Range(0, many.Groups["n"].Success ? int.Parse(many.Groups["n"].Value) : 2).Select(_ => Random.Shared.Next(1, 7)).ToList();
            return $"{string.Join(", ", rolls.SkipLast(1))} and {rolls[^1]}, that's {rolls.Sum()}";
        }
        if (Rx(@"^(?:is|was|will) (?:(?:it|this|this year|(?<y>\d{4})) )(?:be )?a leap year(?: this year)?$").Match(s) is { Success: true } ly)
        {
            int leap = ly.Groups["y"].Success ? int.Parse(ly.Groups["y"].Value) : DateTime.Today.Year;
            if (leap is >= 1 and <= 9999) return DateTime.IsLeapYear(leap) ? $"Yes, {leap} is a leap year" : $"No, {leap} isn't one, {Enumerable.Range(1, 8).Select(i => leap + i).First(x => x > 9999 || DateTime.IsLeapYear(x))} is the next";
        }
        if (Rx(@"^(roll|throw) (a|the|1) (dice|die)$").IsMatch(s)) return $"You rolled a {Random.Shared.Next(1, 7)}";
        if (Rx(@"^(?:pick|choose|give me|say) (?:a |any )?(?:random )?number (?:between|from) (\d{1,9}) (?:and|to) (\d{1,9})$").Match(s) is { Success: true } n)
        {
            var (a, b) = (long.Parse(n.Groups[1].Value), long.Parse(n.Groups[2].Value));
            return Random.Shared.NextInt64(Math.Min(a, b), Math.Max(a, b) + 1).ToString("#,0", CultureInfo.InvariantCulture);
        }
        if (Rx(@"^(find|ring|call|locate|where is|where's) my (phone|mobile|iphone|android|cell ?phone)$").IsMatch(s)) return "I can't ring your phone yet. Google's Find Hub or Apple's Find My can, on their websites";
        if (Rx(@"^(thanks|thank you|thank u|thanks a lot|thank you so much|thank you very much|thanks bolt|thank you bolt|many thanks)$").IsMatch(s)) return "You're welcome";
        if (Rx(@"^(good ?(afternoon|evening|night))( bolt)?$").Match(s) is { Success: true } g) return $"Good {g.Groups[2].Value}";
        if (Rx(@"^(hello|hi|hey|hi there|hello there|are you there|you there|can you hear me|do you hear me|test|testing)( bolt)?$").IsMatch(s)) return "I'm here";
        if (Rx(@"^(how are you|how are you doing|how's it going|how is it going|what's up)( today)?$").IsMatch(s)) return "All good, and ready to help";
        if (Rx(@"^(what can you do|what do you do|how can you help( me)?|what can i (say|ask)( you)?|help( me)?)$").IsMatch(s))
            return "I open apps, files and websites, arrange windows, change settings, play music, set timers and reminders, and watch for things. Try: remind me at 5 to call mom";
        if (Rx(@"^(what is|what's|which|what) (the )?(month|year)( is it| is this)?$").Match(s) is { Success: true } y)
            return y.Groups[3].Value == "year" ? $"It's {DateTime.Now.Year}" : $"It's {DateTime.Now.ToString("MMMM yyyy", CultureInfo.InvariantCulture)}";
        if (Rx(@"^(?:what|which|what's the) week(?: number)?(?: is it| is this)?$").IsMatch(s)) return $"It's week {ISOWeek.GetWeekOfYear(DateTime.Now)}";
        if (Rx(@"^is (?:my |the )?(wi-?fi|bluetooth) (on|off|enabled|disabled|turned on|turned off)$").Match(s) is { Success: true } rq && RadioOn(rq.Groups[1].Value[0] == 'b') is { } on)
            return $"{(on != (rq.Groups[2].Value.Contains("off") || rq.Groups[2].Value.StartsWith("dis")) ? "Yes" : "No")}, {(rq.Groups[1].Value[0] == 'b' ? "Bluetooth" : "Wi-Fi")} is {(on ? "on" : "off")}";
        if (Rx(@"^(good ?bye|bye|bye bye|see you|see you (later|tomorrow|soon)|talk to you later)( bolt)?$").IsMatch(s)) return "Bye! Say Hey Bolt when you need me";
        if (Rx(@"^what(?:'s| is|s)? (?:the )?date(?: is)?(?: it)? (?:on )?(?<n>next |this |on |coming )?(?<d>monday|tuesday|wednesday|thursday|friday|saturday|sunday)$").Match(s) is { Success: true } wd)
        {
            var today = DateTime.Now.Date;
            int ahead = ((int)Enum.Parse<DayOfWeek>(wd.Groups["d"].Value, true) - (int)today.DayOfWeek + 7) % 7;
            return $"{(ahead == 0 && !wd.Groups["n"].Value.StartsWith("next") ? "That's today" : "It's")} {today.AddDays(ahead == 0 && wd.Groups["n"].Value.StartsWith("next") ? 7 : ahead):dddd, d MMMM}";
        }
        if (Rx(@"^(who (made|created|built|developed) you|who is your (maker|creator|developer))$").IsMatch(s)) return "I'm open source: one developer started me, and anyone can read or improve my code on GitHub";
        if (Rx(@"^(are you (always )?(listening|recording)( to me)?( all the time| right now| now)?|do you (always )?(listen|record)( to)?( me| everything)?( all the time)?|is my (voice|microphone|mic) (being )?recorded)$").IsMatch(s))
            return "I only wait for Hey Bolt, on this PC. What you say before that isn't kept and goes nowhere";
        if (Rx(@"^(who are you|what are you|what is your name|what's your name|what is bolt|introduce yourself)$").IsMatch(s)) return "I'm Bolt, the voice assistant on this PC";
        return null;
    }
}
