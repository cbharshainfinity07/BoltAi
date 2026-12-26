using System.Text.RegularExpressions;

namespace Bolt.Shell.Sense;

/// <summary>
/// Turns written short forms into words just before a reply is spoken, so "29°C" is said "29 degrees Celsius",
/// "536 km" "536 kilometers" and "4:30 PM" "four thirty p.m." instead of letter by letter. The card still shows
/// the short form. Only a number followed by a unit is changed, so words like "in" or "am" in a sentence stay.
/// </summary>
public static class SpokenText
{
    const RegexOptions I = RegexOptions.IgnoreCase | RegexOptions.CultureInvariant;
    const string Num = @"(?<n>-?\d+(?:[.,]\d+)*)";

    // unit (as written after a number) → (one, many). Longest first so "km/h" wins over "km".
    static readonly (string Pattern, string One, string Many, bool CaseSensitive)[] Units =
    [
        (@"km²|km2\b|sq\.? ?km", "square kilometer", "square kilometers", false),
        (@"m²|sq\.? ?m\b", "square meter", "square meters", false),
        (@"ft²|sq\.? ?ft", "square foot", "square feet", false),
        (@"°\s?C|º\s?C|℃|deg(?:rees?)?\s?C\b", "degree Celsius", "degrees Celsius", false),
        (@"°\s?F|º\s?F|℉|deg(?:rees?)?\s?F\b", "degree Fahrenheit", "degrees Fahrenheit", false),
        (@"°|º", "degree", "degrees", false),
        (@"km/h|kmph|kph|km/hr", "kilometer per hour", "kilometers per hour", false),
        (@"mph", "mile per hour", "miles per hour", false),
        (@"m/s", "meter per second", "meters per second", false),
        (@"kWh", "kilowatt hour", "kilowatt hours", false),
        (@"km", "kilometer", "kilometers", false),
        (@"cm", "centimeter", "centimeters", false),
        (@"mm", "millimeter", "millimeters", false),
        (@"kg|kgs", "kilogram", "kilograms", false),
        (@"mg", "milligram", "milligrams", false),
        (@"ml", "milliliter", "milliliters", false),
        (@"lbs?", "pound", "pounds", false),
        (@"ft", "foot", "feet", false),
        (@"mi", "mile", "miles", false),
        (@"hPa", "hectopascal", "hectopascals", false),
        (@"TB", "terabyte", "terabytes", true),
        (@"GB", "gigabyte", "gigabytes", true),
        (@"MB", "megabyte", "megabytes", true),
        (@"KB|kB", "kilobyte", "kilobytes", true),
        (@"Gbps", "gigabit per second", "gigabits per second", false),
        (@"Mbps", "megabit per second", "megabits per second", false),
        (@"GHz", "gigahertz", "gigahertz", false),
        (@"MHz", "megahertz", "megahertz", false),
        (@"kW", "kilowatt", "kilowatts", true),
        (@"W", "watt", "watts", true),
        (@"hrs?", "hour", "hours", false),
        (@"mins?", "minute", "minutes", false),
        (@"secs?", "second", "seconds", false),
        (@"ms", "millisecond", "milliseconds", true),
        (@"%", "percent", "percent", false),
        (@"m", "meter", "meters", true),
        (@"C", "degree Celsius", "degrees Celsius", true),
        (@"F", "degree Fahrenheit", "degrees Fahrenheit", true),
    ];

    static readonly Regex[] UnitRx = Units.Select(u => new Regex(
        Num + @"\s?(?:" + u.Pattern + @")(?![\p{L}\d])", u.CaseSensitive ? RegexOptions.CultureInvariant : I)).ToArray();

    // "20-25°C" → "20 to 25°C" first, so the unit lands on the second number.
    static readonly Regex Range = new(@"(?<=\d)\s?[-–‑—]\s?(?=\d+(?:\.\d+)?\s?(?:°|º|℃|℉|km|cm|mm|kg|%|mph|C\b|F\b))", I);
    static readonly Regex Time = new(@"\b(?<h>[01]?\d|2[0-3]):(?<m>[0-5]\d)(?:\s?(?<ap>a\.?\s?m\.?|p\.?\s?m\.?)(?![\p{L}]))?(?![\d:])", I);
    static readonly Regex HourAmPm = new(@"\b(?<h>1[0-2]|[1-9])\s?(?<ap>a\.?m\.?|p\.?m\.?)(?![\p{L}])", I);
    static readonly Regex Rupees = new(@"(?:₹|(?<![\p{L}])(?:Rs\.?|INR))\s?" + Sum + @"(?:\s?(?:INR|rupees?)\b)?", I);
    static readonly Regex Dollars = new(@"(?:US|USD\s?)?\$\s?" + Sum + @"(?:\s?(?:USD|US dollars?|dollars?)\b)?", I);
    static readonly Regex Euros = new(@"€\s?" + Sum + @"(?:\s?(?:EUR|euros?)\b)?", I);
    static readonly Regex Pounds = new(@"£\s?" + Sum + @"(?:\s?(?:GBP|pounds?)\b)?", I);
    const string Sum = @"(?<n>\d[\d,]*(?:\.\d+)?)(?:\s?(?<k>thousand|million|billion|trillion|lakhs?|crores?)\b)?";

    static string Money(Match m, string one, string many)
    {
        string n = m.Groups["n"].Value, k = m.Groups["k"].Value;
        return $"{n}{(k.Length > 0 ? " " + k : "")} {(k.Length == 0 && IsOne(n) ? one : many)}";
    }

    public static string For(string text)
    {
        if (string.IsNullOrWhiteSpace(text)) return text;
        string s = Range.Replace(OtherScript.Replace(text, ""), " to ");
        // "17 000 runs" with one of the narrow spaces that the web likes was read as "seventeen, zero"
        s = Regex.Replace(s, @"(?<=\d)[\u00A0\u2007\u2009\u202F](?=\d{3}(?!\d))", "");
        s = Time.Replace(s, m => SayTime(int.Parse(m.Groups["h"].Value), int.Parse(m.Groups["m"].Value), m.Groups["ap"].Value));
        s = HourAmPm.Replace(s, m => $"{Words(int.Parse(m.Groups["h"].Value))} {AmPm(m.Groups["ap"].Value)}");
        s = Rupees.Replace(s, m => Money(m, "rupee", "rupees"));
        s = Dollars.Replace(s, m => Money(m, "dollar", "dollars"));
        s = Euros.Replace(s, m => Money(m, "euro", "euros"));
        s = Pounds.Replace(s, m => Money(m, "pound", "pounds"));
        for (int i = 0; i < Units.Length; i++)
        {
            var (_, one, many, _) = Units[i];
            s = UnitRx[i].Replace(s, m =>
            {
                string n = m.Groups["n"].Value;
                string sign = n.StartsWith('-') ? "minus " : "";
                return $"{sign}{n.TrimStart('-')} {(IsOne(n) ? one : many)}";
            });
        }
        return s;
    }

    // "station kahaan hai? (स्टेशन कहाँ है?)": the card shows both, the English voice says the first
    static readonly Regex OtherScript = new(@"\s*[(\[（][^()\[\]（）]*[\u0370-\u1DFF\u2E80-\uD7FF\uF900-\uFDFF\uFE70-\uFEFF][^()\[\]（）]*[)\]）]", RegexOptions.CultureInvariant);

    static bool IsOne(string n) => n.TrimStart('-') is "1" or "1.0";

    static string AmPm(string ap) => ap.TrimStart().StartsWith("a", StringComparison.OrdinalIgnoreCase) ? "a.m." : "p.m.";

    /// <summary>4:30 PM → "four thirty p.m.", 4:05 → "four oh five", 4:00 PM → "four p.m.", 16:45 → "four forty five p.m.".</summary>
    static string SayTime(int h, int m, string ap)
    {
        string half;
        if (ap.Length > 0) half = " " + AmPm(ap);
        else if (h >= 13) { half = " p.m."; h -= 12; }
        else if (h == 0) { half = " a.m."; h = 12; }
        else half = "";
        string mins = m == 0 ? (half.Length > 0 ? "" : " o'clock") : m < 10 ? " oh " + Words(m) : " " + Words(m);
        return Words(h) + mins + half;
    }

    static readonly string[] Small = ["zero", "one", "two", "three", "four", "five", "six", "seven", "eight", "nine", "ten",
        "eleven", "twelve", "thirteen", "fourteen", "fifteen", "sixteen", "seventeen", "eighteen", "nineteen"];
    static readonly string[] Tens = ["", "", "twenty", "thirty", "forty", "fifty"];

    static string Words(int n) => n < 20 ? Small[n] : Tens[n / 10] + (n % 10 == 0 ? "" : " " + Small[n % 10]);
}
