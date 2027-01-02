using System.Globalization;

namespace Bolt.Shell.Core;

/// <summary>
/// Bolt speaks English, so the days, months and numbers in its answers are English too, whatever language Windows is in. Until 2027-01-02 a
/// German PC heard "It's on Samstag, 25 Dezember", and a Saudi one got the date of another calendar. The clock keeps the user's 24 or 12 hours.
/// </summary>
public static class Tongue
{
    /// <summary>What the user has set in Windows, for what really depends on it (their money).</summary>
    public static CultureInfo Theirs { get; private set; } = CultureInfo.CurrentCulture;

    /// <summary>Before anything else in Bolt: rules made earlier would still compare letters the user's way (in Turkish "I" isn't "i").</summary>
    public static void English()
    {
        Theirs = CultureInfo.CurrentCulture;
        if (Theirs.TwoLetterISOLanguageName == "en" && Theirs.Calendar is GregorianCalendar) return;
        var en = new CultureInfo("en-US", useUserOverride: false);
        en.DateTimeFormat.ShortDatePattern = "dd/MM/yyyy";
        if (Theirs.DateTimeFormat.ShortTimePattern.Contains('H'))
        {
            en.DateTimeFormat.ShortTimePattern = "HH:mm";
            en.DateTimeFormat.LongTimePattern = "HH:mm:ss";
        }
        CultureInfo.DefaultThreadCurrentCulture = CultureInfo.CurrentCulture = en;
    }
}
