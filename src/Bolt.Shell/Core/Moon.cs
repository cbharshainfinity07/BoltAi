using System.Globalization;
using System.Text.RegularExpressions;

namespace Bolt.Shell.Core;

/// <summary>
/// The moon's phases, worked out on this PC: "is it a full moon tonight", "when is the next new moon". The method is Jean Meeus' (Astronomical
/// Algorithms, chapter 49) with its larger terms, right to within a quarter of an hour; the rule tests hold it against eclipses.
/// </summary>
public static class Moon
{
    static readonly string[] Names = ["new moon", "first quarter", "full moon", "last quarter"];

    /// <summary>The phase number n: whole numbers are new moons since January 2000, .25 first quarters, .5 full moons, .75 last quarters.</summary>
    static DateTime At(double n)
    {
        static double Sin(double degrees) => Math.Sin(degrees * Math.PI / 180);
        double t = n / 1236.85, q = n - Math.Floor(n);
        double day = 2451550.09766 + 29.530588861 * n + 0.00015437 * t * t;
        double m = 2.5534 + 29.10535670 * n, a = 201.5643 + 385.81693528 * n + 0.0107582 * t * t, f = 160.7108 + 390.67050284 * n - 0.0016118 * t * t;
        if (q is < .1 or > .4 and < .6)
            day += -0.4065 * Sin(a) + 0.1727 * Sin(m) + 0.0161 * Sin(2 * a) + 0.0104 * Sin(2 * f) + 0.0073 * Sin(a - m) - 0.0051 * Sin(a + m) + 0.0021 * Sin(2 * m);
        else
            day += -0.6280 * Sin(a) + 0.1717 * Sin(m) - 0.0118 * Sin(a + m) + 0.0086 * Sin(2 * a) + 0.0080 * Sin(2 * f) + 0.0045 * Sin(a - m) + 0.0020 * Sin(2 * m)
                 + (q < .5 ? 1 : -1) * (0.0031 - 0.0004 * Math.Cos(m * Math.PI / 180) + 0.0003 * Math.Cos(a * Math.PI / 180));
        return DateTime.UnixEpoch.AddDays(day - 2440587.5).AddSeconds(-70);          // astronomers' time runs about 70 s ahead of the clock
    }

    /// <summary>The first phase of this kind (0 new, 1 first quarter, 2 full, 3 last quarter) after this moment; both in UTC.</summary>
    public static DateTime Next(int kind, DateTime utc)
    {
        double n = Math.Floor((utc - new DateTime(2000, 1, 6, 18, 14, 0)).TotalDays / 29.530588861) - 1 + kind * .25;
        while (At(n) <= utc) n++;
        return At(n);
    }

    public static string Phase(DateTime local)
    {
        DateTime from = local.Date.ToUniversalTime();
        for (int k = 0; k < 4; k++) if (Next(k, from) < from.AddDays(1)) return Names[k];
        int next = Enumerable.Range(0, 4).MinBy(k => Next(k, from));
        return next switch { 1 => "waxing crescent moon", 2 => "waxing gibbous moon, more than half full", 3 => "waning gibbous moon, more than half full", _ => "waning crescent moon" };
    }

    static readonly Regex Asks = new(@"^(?:what(?:'s| is)?|which|how(?:'s| is)|show me)? ?(?:the )?(?:current )?(?:moon phase|phase of the moon|moon|(?:phase )(?:is )?the moon)(?: is it| like| looking like| in| at)?(?: today| tonight| right now| now)?$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    static readonly Regex When = new(@"^(?:when(?:'s| is| will)?|what day is|how (?:long|many days) (?:until|till|to)) (?:there be |it be )?(?:the |a )?(?:next )?(?<k>full|new) moon(?: be)?$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    static readonly Regex Is = new(@"^(?:is (?:it|there|today|tonight)|will (?:it|there) be) (?:a |the )?(?<k>full|new) moon(?: today| tonight| now)?$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    public static string? For(string s, DateTime now)
    {
        string On(int kind, DateTime after)
        {
            var at = Next(kind, after.ToUniversalTime()).ToLocalTime();
            int days = (at.Date - now.Date).Days;
            return $"{(days == 0 ? "today" : days == 1 ? "tomorrow" : "on " + at.ToString("dddd, d MMMM", CultureInfo.InvariantCulture))}, at {at.ToString("h:mm tt", CultureInfo.InvariantCulture)}";
        }
        if (Is.Match(s) is { Success: true } i)
        {
            int kind = i.Groups["k"].Value.StartsWith("f", StringComparison.OrdinalIgnoreCase) ? 2 : 0;
            return Phase(now) == Names[kind] ? $"Yes, it's a {Names[kind]} {On(kind, now.Date)}" : $"No, the next {Names[kind]} is {On(kind, now)}";
        }
        if (When.Match(s) is { Success: true } w)
        {
            int kind = w.Groups["k"].Value.StartsWith("f", StringComparison.OrdinalIgnoreCase) ? 2 : 0;
            return $"The next {Names[kind]} is {On(kind, now)}";
        }
        if (!Asks.IsMatch(s) || s.Trim().Equals("moon", StringComparison.OrdinalIgnoreCase)) return null;
        string phase = Phase(now);
        return Array.IndexOf(Names, phase) >= 0 ? $"It's a {(phase.EndsWith("moon") ? phase : phase + " moon")} today" : $"It's a {phase}. The next full moon is {On(2, now)}";
    }
}
