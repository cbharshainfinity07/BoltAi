using System.Globalization;
using Bolt.Shell.Sense;

/// <summary>Calendar files as Google, Outlook and iCloud write them (made up, no real calendar): what is on, and when. Times are compared in UTC, so it doesn't matter where this runs.</summary>
static class CalendarCases
{
    const string File = """
        BEGIN:VCALENDAR
        PRODID:-//Google Inc//Google Calendar 70.9054//EN
        VERSION:2.0
        BEGIN:VTIMEZONE
        TZID:America/New_York
        BEGIN:STANDARD
        DTSTART:19701101T020000
        RRULE:FREQ=YEARLY;BYMONTH=11;BYDAY=1SU
        END:STANDARD
        END:VTIMEZONE
        BEGIN:VEVENT
        DTSTART:20261228T043000Z
        DTEND:20261228T050000Z
        UID:one@test
        SUMMARY:Dentist\, with a name that is so long that the calendar breaks
          it into two lines
        LOCATION:Main Street 5\nSecond floor
        BEGIN:VALARM
        ACTION:DISPLAY
        SUMMARY:Not this one
        TRIGGER:-P0DT0H30M0S
        END:VALARM
        END:VEVENT
        BEGIN:VEVENT
        DTSTART;TZID=Asia/Kolkata:20261102T090000
        DTEND;TZID=Asia/Kolkata:20261102T093000
        RRULE:FREQ=WEEKLY;BYDAY=MO,WE
        EXDATE;TZID=Asia/Kolkata:20261230T090000
        UID:standup@test
        SUMMARY:Standup
        END:VEVENT
        BEGIN:VEVENT
        DTSTART;TZID=Asia/Kolkata:20270104T110000
        DTEND;TZID=Asia/Kolkata:20270104T113000
        RECURRENCE-ID;TZID=Asia/Kolkata:20270104T090000
        UID:standup@test
        SUMMARY:Standup (later)
        END:VEVENT
        BEGIN:VEVENT
        DTSTART;TZID=America/New_York:20270301T090000
        DTEND;TZID=America/New_York:20270301T100000
        RRULE:FREQ=WEEKLY;COUNT=4
        UID:clocks@test
        SUMMARY:New York call
        END:VEVENT
        BEGIN:VEVENT
        DTSTART;TZID=India Standard Time:20260130T170000
        DTEND;TZID=India Standard Time:20260130T180000
        RRULE:FREQ=MONTHLY;BYDAY=-1FR
        UID:lastfriday@test
        SUMMARY:Month end
        END:VEVENT
        BEGIN:VEVENT
        DTSTART;VALUE=DATE:20240229
        DTEND;VALUE=DATE:20240301
        RRULE:FREQ=YEARLY
        UID:leap@test
        SUMMARY:Leap birthday
        END:VEVENT
        BEGIN:VEVENT
        DTSTART;VALUE=DATE:20270110
        DTEND;VALUE=DATE:20270113
        UID:trip@test
        SUMMARY:Goa trip
        END:VEVENT
        BEGIN:VEVENT
        DTSTART:20270118T100000Z
        DTEND:20270118T110000Z
        RRULE:FREQ=DAILY;INTERVAL=2;UNTIL=20270122T100000Z
        UID:gym@test
        SUMMARY:Gym
        END:VEVENT
        BEGIN:VEVENT
        DTSTART:20270119T100000Z
        DTEND:20270119T110000Z
        STATUS:CANCELLED
        UID:off@test
        SUMMARY:Called off
        END:VEVENT
        END:VCALENDAR
        """;

    static readonly (string From, string Until, string Want)[] Cases =
    [
        ("2026-12-28", "2026-12-29", "12-28 03:30 Standup | 12-28 04:30 Dentist, with a name that is so long that the calendar breaks it into two lines @Main Street 5 Second floor"),
        ("2026-12-30", "2026-12-31", ""),                                                                                 // the one Wednesday that is left out
        ("2027-01-04", "2027-01-05", "01-04 05:30 Standup (later)"),                                                      // moved from 9 to 11
        ("2027-01-06", "2027-01-07", "01-06 03:30 Standup"),
        ("2027-03-01", "2027-04-20", "03-01 14:00 New York call | 03-08 14:00 New York call | 03-15 13:00 New York call | 03-22 13:00 New York call"),     // 9 o'clock there, also after their clocks change; 4 times
        ("2027-01-20", "2027-02-27", "01-29 11:30 Month end | 02-26 11:30 Month end"),
        ("2027-01-11", "2027-01-12", "01-10 all day Goa trip"),                                                           // the second day of it
        ("2027-01-17", "2027-01-26", "01-18 10:00 Gym | 01-20 10:00 Gym | 01-22 10:00 Gym"),
        ("2027-02-27", "2027-03-01", ""),                                                                                 // 29 February only in leap years
        ("2028-02-28", "2028-03-01", "02-29 all day Leap birthday"),
    ];

    public static (int All, int Bad) Run()
    {
        int bad = 0;
        var all = Ics.Parse(File.ReplaceLineEndings("\r\n"));
        static DateTime Local(string d) => TimeZoneInfo.ConvertTimeFromUtc(DateTime.SpecifyKind(DateTime.Parse(d, CultureInfo.InvariantCulture), DateTimeKind.Utc), TimeZoneInfo.Local);
        foreach (var (from, until, want) in Cases)
        {
            bool days = want.Contains("all day") || from == "2027-02-27";
            var found = days ? Ics.Between(all, DateTime.Parse(from), DateTime.Parse(until)) : Ics.Between(all, Local(from), Local(until));
            var got = string.Join(" | ", found.Where(e => days ? e.AllDay : !e.AllDay && (want.Contains("Standup") || from == "2026-12-30" || e.Subject != "Standup") && (want.Contains("Month end") || e.Subject != "Month end") && (want.Contains("Gym") || e.Subject != "Gym"))
                .Select(e => $"{(e.AllDay ? e.Start.ToString("MM-dd") + " all day" : TimeZoneInfo.ConvertTimeToUtc(DateTime.SpecifyKind(e.Start, DateTimeKind.Unspecified), TimeZoneInfo.Local).ToString("MM-dd HH:mm"))} {e.Subject}{(e.Place.Length > 0 ? " @" + e.Place : "")}"));
            if (got == want) continue;
            bad++;
            Console.WriteLine($"CALENDAR {from} want {want}\n            got {got}");
        }
        foreach (var page in new[] { "<!doctype html><html><title>Google Calendar</title>", "", "{}" })
            try { Ics.Parse(page); bad++; Console.WriteLine("CALENDAR took a web page for a calendar"); } catch (FormatException) { }
        return (Cases.Length + 3, bad);
    }
}
