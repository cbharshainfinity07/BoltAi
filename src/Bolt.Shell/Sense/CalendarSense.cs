using Bolt.Shell.Core;
using Serilog;
using Windows.ApplicationModel.Appointments;

namespace Bolt.Shell.Sense;

/// <summary>
/// Reminders for events in the Windows calendar (accounts added to Windows / the Calendar app; the new Outlook keeps
/// its own calendar that Windows can't read). Not polled: one timer is set for the next reminder, and the list is
/// read again when Windows says the calendar changed (and at least every 6 hours, for a new day).
/// Needs the package identity and Windows' calendar permission (Privacy & security › Calendar). Google, Outlook and iCloud calendars come in
/// through the user's own link (CalendarLink.cs).
/// </summary>
public sealed class CalendarSense : ISenseSource
{
    public static string Status { get; private set; } = "Off";
    public string Name => "Calendar";
    static readonly TimeSpan DefaultLead = TimeSpan.FromMinutes(10);
    /// <summary>Windows says when its calendar changed; the one behind the user's link has to be read again to know.</summary>
    static TimeSpan Refresh => CalendarLink.On ? TimeSpan.FromMinutes(30) : TimeSpan.FromHours(6);

    AppointmentStore? _store;
    Action<SenseEvent>? _raise;
    Timer? _timer;
    readonly HashSet<string> _done = new();
    List<(DateTimeOffset At, CalendarEvent E)> _upcoming = new();
    bool _disposed;

    public void Start(Action<SenseEvent> raise)
    {
        _raise = raise;
        _timer = new Timer(_ => _ = FireAsync(), null, Timeout.Infinite, Timeout.Infinite);
        CalendarLink.Changed += OnLink;
        _ = InitAsync();
    }

    void OnLink() => _ = ScheduleAsync();

    async Task InitAsync()
    {
        try
        {
            if (!NotifySense.IsPackaged && CalendarLink.On) { await ScheduleAsync(); return; }
            if (!NotifySense.IsPackaged) { Status = "Not in this version yet: Windows only shares the calendar with apps installed as a signed package"; Log.Information("Calendar: {Status}", Status); return; }
            _store = await AppointmentManager.RequestStoreAsync(AppointmentStoreAccessType.AllCalendarsReadOnly);
            if (_store is null && CalendarLink.On) { await ScheduleAsync(); return; }
            if (_store is null) { Status = "No access — allow Bolt in Settings › Privacy & security › Calendar"; Log.Information("Calendar: {Status}", Status); return; }
            _store.ChangeTracker.Enable();
            _store.StoreChanged += (store, e) => { var d = e.GetDeferral(); _ = ScheduleAsync().ContinueWith(t => d.Complete()); };
            await ScheduleAsync();
            await DevTestAsync();
        }
        catch (Exception ex) { Status = "Couldn't open the Windows calendar"; Log.Warning(ex, "Calendar: {Status}", Status); }
    }

    /// <summary>What's on between two times, from Windows' calendar and the user's link; null if Bolt can see neither.</summary>
    public static async Task<List<CalendarEvent>?> Read(DateTime from, DateTime until)
    {
        var linked = await CalendarLink.Read(from, until);
        var own = await Windows(from, until);
        if (linked is null || own is null) return linked ?? own;
        return [.. linked.Concat(own.Where(o => !linked.Any(l => l.Start == o.Start && l.Subject == o.Subject))).OrderBy(e => e.Start)];
    }

    static async Task<List<CalendarEvent>?> Windows(DateTime from, DateTime until)
    {
        try
        {
            if (!NotifySense.IsPackaged) return null;
            var store = await AppointmentManager.RequestStoreAsync(AppointmentStoreAccessType.AllCalendarsReadOnly);
            if (store is null || (await store.FindAppointmentCalendarsAsync(FindAppointmentCalendarsOptions.IncludeHidden)).Count == 0) return null;
            var opts = new FindAppointmentsOptions();
            foreach (var p in new[] { AppointmentProperties.Subject, AppointmentProperties.Location, AppointmentProperties.StartTime, AppointmentProperties.Duration, AppointmentProperties.AllDay })
                opts.FetchProperties.Add(p);
            var list = await store.FindAppointmentsAsync(from, until - from, opts);
            return [.. list.OrderBy(a => a.StartTime).Select(a => new CalendarEvent(a.StartTime.LocalDateTime, a.StartTime.LocalDateTime + a.Duration, a.AllDay,
                string.IsNullOrWhiteSpace(a.Subject) ? "Something without a name" : a.Subject.Trim(), a.Location ?? ""))];
        }
        catch (Exception ex) { Log.Warning("Calendar: couldn't read it ({Err})", ex.Message); return null; }
    }

    async Task ScheduleAsync()
    {
        if (_disposed || _store is null && !CalendarLink.On) return;
        var now = DateTimeOffset.Now;
        var found = new List<(DateTimeOffset At, CalendarEvent E)>();
        if (_store is not null)
        {
            var opts = new FindAppointmentsOptions();
            foreach (var p in new[] { AppointmentProperties.Subject, AppointmentProperties.Location, AppointmentProperties.StartTime,
                         AppointmentProperties.Duration, AppointmentProperties.Reminder, AppointmentProperties.AllDay })
                opts.FetchProperties.Add(p);
            foreach (var a in await _store.FindAppointmentsAsync(now.AddMinutes(-1), TimeSpan.FromHours(24), opts))
                found.Add((a.StartTime - (a.Reminder ?? DefaultLead), new(a.StartTime.LocalDateTime, a.StartTime.LocalDateTime + a.Duration, a.AllDay, a.Subject, a.Location)));
        }
        foreach (var e in await CalendarLink.Read(now.LocalDateTime, now.LocalDateTime.AddHours(24)) ?? [])
            if (!found.Any(x => x.E.Start == e.Start && x.E.Subject == e.Subject)) found.Add((new DateTimeOffset(e.Start) - DefaultLead, e));
        _upcoming = [.. found.Where(x => !x.E.AllDay && x.E.Start > now.LocalDateTime).OrderBy(x => x.At)];
        Status = _upcoming.Count == 0 ? "On — nothing in the next 24 hours" : $"On — {_upcoming.Count} event(s) in the next 24 hours";
        Log.Information("Calendar: {N} timed event(s) in the next 24 h", _upcoming.Count);

        var next = _upcoming.Where(x => !_done.Contains(Key(x.E))).Select(x => x.At).DefaultIfEmpty(now + Refresh).Min();
        var due = next - now;
        Log.Information("Calendar: next check at {At:T}", now + (due < TimeSpan.Zero ? TimeSpan.Zero : due > Refresh ? Refresh : due));
        if (due < TimeSpan.Zero) due = TimeSpan.Zero;
        if (due > Refresh) due = Refresh;
        _timer?.Change(due, Timeout.InfiniteTimeSpan);
    }

    /// <summary>
    /// Developer check: if %LOCALAPPDATA%\Bolt\calendar-test.flag exists at start, Bolt makes its own "Bolt test"
    /// calendar (it never writes to your calendars) with one event whose reminder is due in 1–2 minutes, then deletes that
    /// calendar four minutes later. The flag file is removed straight away.
    /// </summary>
    async Task DevTestAsync()
    {
        var flag = System.IO.Path.Combine(SettingsStore.DataDir, "calendar-test.flag");
        var clean = System.IO.Path.Combine(SettingsStore.DataDir, "calendar-cleanup.flag");
        bool test = System.IO.File.Exists(flag), cleanup = System.IO.File.Exists(clean);
        if (!test && !cleanup) return;
        if (test) System.IO.File.Delete(flag);
        if (cleanup) System.IO.File.Delete(clean);
        try
        {
            var own = await AppointmentManager.RequestStoreAsync(AppointmentStoreAccessType.AppCalendarsReadWrite);
            // remove test calendars left by an earlier run (only Bolt's own; it can't see or change yours here)
            foreach (var old in await own.FindAppointmentCalendarsAsync())
                if (old.DisplayName == "Bolt test") { await old.DeleteAsync(); Log.Information("Calendar: old test calendar deleted"); }
            if (!test) return;
            var cal = await own.CreateAppointmentCalendarAsync("Bolt test");
            var a = new Appointment
            {
                Subject = "Bolt test event", Location = "Test room",
                // calendars keep whole minutes: start 12 minutes after the next minute, so the reminder is 1–2 min away
                StartTime = new DateTimeOffset(DateTime.Now.Year, DateTime.Now.Month, DateTime.Now.Day, DateTime.Now.Hour, DateTime.Now.Minute, 0, DateTimeOffset.Now.Offset).AddMinutes(12),
                Duration = TimeSpan.FromMinutes(15),
                Reminder = TimeSpan.FromMinutes(10),
            };
            await cal.SaveAppointmentAsync(a);
            Log.Information("Calendar: test event saved in Bolt's own test calendar (reminder due {At:T})", a.StartTime - a.Reminder!.Value);
            _ = Task.Delay(TimeSpan.FromMinutes(4)).ContinueWith(async _ => { await cal.DeleteAsync(); Log.Information("Calendar: test calendar deleted"); });
        }
        catch (Exception ex) { Log.Warning(ex, "Calendar: test event failed"); }
    }

    static string Key(CalendarEvent e) => $"{e.Subject}|{e.Start:O}";

    async Task FireAsync()
    {
        if (_disposed) return;
        var now = DateTimeOffset.Now;
        foreach (var (at, e) in _upcoming.Where(x => x.At <= now.AddSeconds(1) && x.E.Start > now.LocalDateTime.AddMinutes(-1)))
        {
            if (!_done.Add(Key(e))) continue;
            int mins = (int)Math.Max(0, Math.Round((e.Start - now.LocalDateTime).TotalMinutes));
            string when = mins == 0 ? "now" : $"in {mins} min";
            string line2 = $"{e.Start:t} · {when}" + (string.IsNullOrWhiteSpace(e.Place) ? "" : $" · {e.Place}");
            var c = IslandContent.Card(IslandStateId.CalendarAlert, string.IsNullOrWhiteSpace(e.Subject) ? "Event" : e.Subject, line2);
            Log.Information("Calendar: reminder shown ({When})", when);
            _raise?.Invoke(new SenseEvent(Name, c, TimeSpan.FromSeconds(12), SenseClock.Now, "Calendar reminder"));
        }
        await ScheduleAsync();
    }

    public void Dispose() { _disposed = true; CalendarLink.Changed -= OnLink; _timer?.Dispose(); _timer = null; Status = "Off"; }
}
