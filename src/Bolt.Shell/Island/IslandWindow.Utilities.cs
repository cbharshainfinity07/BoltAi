using System.Windows.Threading;
using Bolt.Shell.Core;
using Serilog;

namespace Bolt.Shell.Island;

/// <summary>Phase 5: the timer and stopwatch on the island.</summary>
public sealed partial class IslandWindow
{
    readonly CountdownTimer _timer = new();
    readonly StopwatchModel _stopwatch = new();
    DispatcherTimer? _utilTick;
    UtilKind _utilFront = UtilKind.Timer;   // which one the island shows when both are running
    int _setupMin;

    static bool IsUtilOpen(IslandStateId id) =>
        id is IslandStateId.TimerSetup or IslandStateId.TimerExpanded or IslandStateId.StopwatchExpanded or IslandStateId.ClipHistory or IslandStateId.Notes
        or IslandStateId.SysMonitor or IslandStateId.Launcher;

    /// <summary>Clipboard history (opt-in, memory only) and quick notes (saved on this PC).</summary>
    public Sense.ClipboardWatch Clips { get; } = new();
    public NotesStore Notes { get; } = new();
    int _listOff;
    string? _copiedText;
    UI.NoteEditor? _editor;

    readonly Sense.SystemMonitor _sysmon = new();
    DispatcherTimer? _monTick;
    readonly Dictionary<string, Artwork?> _appIcons = new();
    /// <summary>"Edit" on the launcher card: the app opens Settings.</summary>
    public event Action? SettingsRequested;

    /// <summary>The utility to show at rest (null when none is running, or it's switched off).</summary>
    UtilView? ActiveUtil()
    {
        var s = _settings.Current;
        bool t = s.UtilTimer && _timer.Active, w = s.UtilStopwatch && _stopwatch.Active;
        if (t && (!w || _utilFront == UtilKind.Timer)) return _timer.View();
        if (w) return _stopwatch.View();
        return null;
    }

    /// <summary>The clock card, with a button per utility that's on.</summary>
    IslandContent Home(IslandContent c)
    {
        if (c.Id != IslandStateId.Clock) return c;
        var st = _settings.Current;
        int mask = (st.UtilTimer ? 1 : 0) | (st.UtilStopwatch ? 2 : 0) | (st.UtilNotes ? 4 : 0) | (st.UtilClipboard ? 8 : 0)
            | (st.UtilMonitor ? 16 : 0) | (st.UtilLauncher ? 32 : 0);
        return mask == 0 ? c : c with { Variant = mask, ExpandedH = 124 };
    }

    (float X, float Y, float W, float H) CardBox(double h)
    {
        var d = IslandSpec.Dims(ShapeKind.Expanded, h, _settings.Current.Placement, false, false);
        return ((float)(IslandSpec.CanvasW / 2 - d.W / 2), (float)d.Top, (float)d.W, (float)d.H);
    }

    static bool Hit(Box b, float x, float y, float slop = 4) =>
        x >= b.X - slop && x <= b.X + b.W + slop && y >= b.Y - slop && y <= b.Y + b.H + slop;

    // ------------------------------------------------------------------ public (tray menu)

    public void StartTimer(int minutes)
    {
        if (!_settings.Current.UtilTimer) return;
        _timer.Start(TimeSpan.FromMinutes(minutes));
        _utilFront = UtilKind.Timer;
        _settings.Update(s => s.TimerMinutes = minutes);
        Log.Information("Timer started: {Min} min", minutes);
        ArmUtil();
        ShowUtil(expanded: false);
    }

    public void OpenTimerSetup()
    {
        if (!_settings.Current.UtilTimer) return;
        if (_timer.Active) { _utilFront = UtilKind.Timer; ShowUtil(true); return; }
        _setupMin = Math.Clamp(_settings.Current.TimerMinutes, 1, 180);
        ShowContent(IslandContent.ForTimerSetup(_setupMin));
    }

    public void OpenStopwatch()
    {
        if (!_settings.Current.UtilStopwatch) return;
        _utilFront = UtilKind.Stopwatch;
        ShowContent(IslandContent.ForUtil(_stopwatch.View(), true));
        ArmUtil();
    }

    (bool T, bool W, bool N, bool C, bool M, bool L, bool S)? _utilOn;

    /// <summary>
    /// Settings changed (and once at start): a utility switched off stops at once so it costs nothing — the timer and
    /// stopwatch reset, the clipboard listener is removed and its list emptied. The clock card updates its buttons.
    /// </summary>
    public void ApplyUtilSettings()
    {
        var s = _settings.Current;
        var now = (s.UtilTimer, s.UtilStopwatch, s.UtilNotes, s.UtilClipboard, s.UtilMonitor, s.UtilLauncher, s.UtilShelf);
        if (_utilOn == now) return;
        bool first = _utilOn is null;
        _utilOn = now;
        if (first) { Clips.Changed += RefreshList; Notes.Changed += RefreshList; }
        if (!s.UtilTimer) _timer.Cancel();
        if (!s.UtilStopwatch) _stopwatch.Reset();
        Clips.Enable(_hwnd, s.UtilClipboard);
        EnableShelf(s.UtilShelf);
        if (!s.UtilNotes) _editor?.Close();
        ArmUtil();
        if (first) return;
        if (_content.Id == IslandStateId.Clock) { _content = Home(IslandContent.For(IslandStateId.Clock, DateTime.Now)); Push(); }
        else if (_content.Id is >= IslandStateId.TimerSetup and <= IslandStateId.ShelfCompact or IslandStateId.Shelf || _content.Util is not null) ShowRest();
    }

    // ------------------------------------------------------------------ system monitor

    public void ShowMonitor()
    {
        if (!_settings.Current.UtilMonitor) return;
        _sysmon.Prime();
        ShowContent(IslandContent.ForMonitor(null));
        _monTick ??= new DispatcherTimer(DispatcherPriority.Background, _ui);
        _monTick.Tick -= MonitorTick; _monTick.Tick += MonitorTick;
        _monTick.Interval = TimeSpan.FromMilliseconds(400);   // first reading soon, then once a second
        _monTick.Start();
        Log.Information("System monitor: open (sampling once a second while shown)");
    }

    void MonitorTick(object? sender, EventArgs e)
    {
        if (_content.Id != IslandStateId.SysMonitor) { _monTick!.Stop(); Log.Information("System monitor: closed, sampling stopped"); return; }
        _monTick!.Interval = TimeSpan.FromSeconds(1);
        _content = IslandContent.ForMonitor(_sysmon.Sample());
        Push();
    }

    // ------------------------------------------------------------------ launcher

    public void ShowLauncher()
    {
        if (!_settings.Current.UtilLauncher) return;
        ShowContent(LauncherCard());
    }

    IslandContent LauncherCard()
    {
        var items = _settings.Current.PinnedApps.Take(6).Select(a =>
        {
            if (!_appIcons.TryGetValue(a.Id, out var icon)) _appIcons[a.Id] = icon = Sense.AppCatalog.Icon(a);   // once per app
            return new LaunchItem(a.Name, icon);
        }).ToList();
        return IslandContent.ForLauncher(items);
    }

    void ClickLauncher(float x, float y)
    {
        var pins = _settings.Current.PinnedApps.Take(6).ToList();
        var (bx, by, bw, bh) = CardBox(_content.ExpandedH);
        var head = OutputRects.For(bx, by, bw, bh, 0);
        if (Hit(head.More, x, y, 6)) { ShowRest(); SettingsRequested?.Invoke(); return; }
        var slots = UtilRects.AppSlots(bx, by, bw, bh, pins.Count);
        for (int i = 0; i < pins.Count; i++)
            if (Hit(slots[i], x, y, 3)) { Sense.AppCatalog.Launch(pins[i]); ShowRest(); return; }
        ShowRest();
    }

    public void ShowClipboard()
    {
        if (!_settings.Current.UtilClipboard) return;
        _listOff = 0; _copiedText = null;
        ShowContent(ClipCard());
    }

    public void ShowNotes()
    {
        if (!_settings.Current.UtilNotes) return;
        _listOff = 0;
        ShowContent(NotesCard());
    }

    /// <summary>Opens the typing card under the island (the island itself never takes the keyboard).</summary>
    public void OpenNoteEditor(NoteItem? note)
    {
        if (!_settings.Current.UtilNotes) return;
        _editor?.Close();
        ShowRest();
        _editor = new UI.NoteEditor(Notes, note);
        _editor.Closed += (_, _) => { _editor = null; ShowNotes(); };
        _editor.Show();
    }

    static string FirstLine(string t)
    {
        t = t.Trim();
        int nl = t.IndexOfAny(['\r', '\n']);
        return System.Text.RegularExpressions.Regex.Replace(nl >= 0 ? t[..nl] : t, @"\s+", " ");
    }

    static string When(DateTime t)
    {
        var d = DateTime.Now - t;
        return d.TotalMinutes < 1 ? "now" : d.TotalMinutes < 60 ? $"{(int)d.TotalMinutes}m"
            : t.Date == DateTime.Today ? t.ToString("t") : t.ToString("d MMM");
    }

    IslandContent ClipCard()
    {
        var rows = Clips.Items.Select(c => c.Hidden
            ? new ListRow("Hidden (looks like a code or bank text)", c.Text == _copiedText ? "Copied" : When(c.Time), Dim: true, Accent: c.Text == _copiedText)
            : new ListRow(FirstLine(c.Text), c.Text == _copiedText ? "Copied" : When(c.Time), Accent: c.Text == _copiedText)).ToList();
        _listOff = Math.Clamp(_listOff, 0, Math.Max(0, rows.Count - IslandContent.MaxOutputRows));
        return IslandContent.ForList(IslandStateId.ClipHistory, "Clipboard", rows.Count > 0 ? "Clear" : "", "Copy some text and it shows up here.", rows, _listOff);
    }

    IslandContent NotesCard()
    {
        var rows = Notes.Items.Select(n => new ListRow(FirstLine(n.Text), When(n.Time))).ToList();
        _listOff = Math.Clamp(_listOff, 0, Math.Max(0, rows.Count - IslandContent.MaxOutputRows));
        return IslandContent.ForList(IslandStateId.Notes, "Notes", "New note", "No notes yet.", rows, _listOff);
    }

    /// <summary>The list on screen changed underneath (a new copy, a saved note).</summary>
    void RefreshList()
    {
        if (_content.Id == IslandStateId.ClipHistory) { _content = ClipCard(); Push(); }
        else if (_content.Id == IslandStateId.Notes) { _content = NotesCard(); Push(); }
    }

    void WheelList(int delta)
    {
        int step = delta / 120; if (step == 0) step = Math.Sign(delta);
        _listOff -= step;   // wheel up = towards the newest
        RefreshList();
    }

    void ClickList(float x, float y)
    {
        var rows = _content.Rows ?? [];
        int n = Math.Clamp(rows.Count - _listOff, 0, IslandContent.MaxOutputRows);
        var (bx, by, bw, bh) = CardBox(_content.ExpandedH);
        var r = OutputRects.For(bx, by, bw, bh, n);
        bool notes = _content.Id == IslandStateId.Notes;
        if (Hit(r.More, x, y, 6) && _content.Line2.Length > 0)
        {
            if (notes) OpenNoteEditor(null);
            else { Clips.Clear(); Log.Information("Clipboard history cleared"); RefreshList(); }
            return;
        }
        for (int i = 0; i < n; i++)
        {
            if (!Hit(r.Rows[i], x, y, 1)) continue;
            int k = _listOff + i;
            if (notes) { if (k < Notes.Items.Count) OpenNoteEditor(Notes.Items[k]); }
            else if (k < Clips.Items.Count)
            {
                var text = Clips.Items[k].Text;
                if (Sense.ClipboardWatch.CopyBack(text)) { _copiedText = text; _listOff = 0; RefreshList(); }
            }
            return;
        }
        ShowRest();
    }

    // ------------------------------------------------------------------ internals

    void ShowContent(IslandContent c)
    {
        _eventTs = 0; _activityTimer.Stop(); _clockTimer.Stop(); _collapseTimer.Stop();
        _mediaExpanded = false; _expireOnLeave = false;
        _content = c;
        Push(); StateChanged?.Invoke(c.Id);
        if (!_hover && IsUtilOpen(c.Id)) _collapseTimer.Start();   // opened from the tray: fold away if not used
    }

    void ShowUtil(bool expanded)
    {
        if (!expanded) { ShowRest(); return; }
        var v = _utilFront == UtilKind.Stopwatch && _stopwatch.Active || !_timer.Active ? _stopwatch.View() : _timer.View();
        ShowContent(IslandContent.ForUtil(v, true));
    }

    /// <summary>Compact pill or bubble clicked: open the running one.</summary>
    void OpenUtil()
    {
        if (ActiveUtil() is not { } u) { ShowRest(); return; }
        _utilFront = u.Kind;
        ShowContent(IslandContent.ForUtil(u, true));
        ArmUtil();
    }

    /// <summary>
    /// One timer for both utilities, running only while one is active. Ticks on the second boundary
    /// (so the countdown turns over on time), or every 100 ms while the stopwatch card shows tenths.
    /// </summary>
    void ArmUtil()
    {
        bool need = _timer.State == TimerState.Running || (_stopwatch.Running && _settings.Current.UtilStopwatch);
        if (!need) { _utilTick?.Stop(); return; }
        if (_utilTick is null)
        {
            _utilTick = new DispatcherTimer(DispatcherPriority.Render);
            _utilTick.Tick += (_, _) => UtilTick();
        }
        _utilTick.Interval = NextTick();
        _utilTick.Start();
    }

    TimeSpan NextTick()
    {
        if (_content.Id == IslandStateId.StopwatchExpanded && _stopwatch.Running) return TimeSpan.FromMilliseconds(100);
        if (_timer.State == TimerState.Running)
        {
            var r = _timer.Remaining;
            long ms = (long)r.TotalMilliseconds % 1000;
            return TimeSpan.FromMilliseconds(Math.Max(15, ms + 5));
        }
        long e = (long)_stopwatch.Elapsed.TotalMilliseconds % 1000;
        return TimeSpan.FromMilliseconds(Math.Max(15, 1000 - e + 5));
    }

    void UtilTick()
    {
        _utilTick!.Stop();
        if (_timer.CheckDone())
        {
            Log.Information("Timer done ({Label})", CountdownTimer.Label(_timer.Duration));
            System.Media.SystemSounds.Exclamation.Play();
            _content = IslandContent.ForTimerDone(CountdownTimer.Label(_timer.Duration));
            _eventTs = 0; _activityTimer.Stop(); _collapseTimer.Stop(); _clockTimer.Stop(); _mediaExpanded = false;
            Push(); StateChanged?.Invoke(_content.Id);
            ArmUtil();
            return;
        }
        RefreshUtil();
        ArmUtil();
    }

    /// <summary>New numbers into whatever is showing a utility right now.</summary>
    void RefreshUtil()
    {
        switch (_content.Id)
        {
            case IslandStateId.TimerExpanded: _content = _content with { Util = _timer.View() }; break;
            case IslandStateId.StopwatchExpanded: _content = _content with { Util = _stopwatch.View() }; break;
            case IslandStateId.TimerCompact or IslandStateId.StopwatchCompact:
                if (ActiveUtil() is { } u) _content = IslandContent.ForUtil(u, false); else { ShowRest(); return; }
                break;
            default:
                if (_content.Util is null) return;
                if (ActiveUtil() is { } b) _content = _content with { Util = b };
                else _content = _content with { Util = null, Split = _content.Media is not null || (_content.Id == IslandStateId.MediaCompact && _media?.Other is not null) };
                break;
        }
        Push();
    }

    void WheelTimer(int delta)
    {
        int step = delta / 120; if (step == 0) step = Math.Sign(delta);   // one minute per notch
        _setupMin = Math.Clamp(_setupMin + step, 1, 180);
        _content = IslandContent.ForTimerSetup(_setupMin); Push();
    }

    /// <summary>Clock card: its utility buttons. False = not on a button.</summary>
    bool ClickHome(float x, float y)
    {
        var tools = ContentPainter.HomeTools(_content.Variant);
        if (tools.Count == 0) return false;
        var (bx, by, bw, bh) = CardBox(_content.ExpandedH);
        var btn = UtilRects.HomeButtons(bx, by, bw, bh, tools.Count);
        for (int i = 0; i < tools.Count; i++)
        {
            if (!Hit(btn[i], x, y)) continue;
            switch (tools[i].Item1)
            {
                case IconId.Timer: OpenTimerSetup(); break;
                case IconId.Stopwatch: OpenStopwatch(); break;
                case IconId.Note: ShowNotes(); break;
                case IconId.Gauge: ShowMonitor(); break;
                case IconId.Grid: ShowLauncher(); break;
                default: ShowClipboard(); break;
            }
            return true;
        }
        return false;
    }

    void ClickUtil(float x, float y)
    {
        var (bx, by, bw, bh) = CardBox(_content.ExpandedH);
        var r = UtilRects.For(bx, by, bw, bh);
        switch (_content.Id)
        {
            case IslandStateId.TimerSetup:
                if (Hit(r.Start, x, y)) { StartTimer(_setupMin); return; }
                for (int i = 0; i < r.Presets.Length; i++)
                    if (Hit(r.Presets[i], x, y, 3)) { _setupMin = UtilRects.PresetMinutes[i]; _content = IslandContent.ForTimerSetup(_setupMin); Push(); return; }
                ShowRest();
                return;

            case IslandStateId.TimerExpanded:
                if (Hit(r.Main, x, y)) { if (_timer.State == TimerState.Running) _timer.Pause(); else _timer.Resume(); }
                else if (Hit(r.Side, x, y)) { _timer.Cancel(); Log.Information("Timer cancelled"); ArmUtil(); ShowRest(); return; }
                else if (Hit(r.Chip, x, y)) _timer.Add(TimeSpan.FromMinutes(1));
                else { ShowRest(); return; }
                _content = _content with { Util = _timer.View() }; Push(); ArmUtil();
                return;

            case IslandStateId.StopwatchExpanded:
                if (Hit(r.Main, x, y)) { if (_stopwatch.Running) _stopwatch.Pause(); else _stopwatch.Start(); }
                else if (Hit(r.Side, x, y)) { _stopwatch.Reset(); ArmUtil(); ShowRest(); return; }
                else if (Hit(r.Chip, x, y)) _stopwatch.Lap();
                else { ShowRest(); return; }
                _content = _content with { Util = _stopwatch.View() }; Push(); ArmUtil();
                return;

            case IslandStateId.TimerDone:
                _timer.Dismiss();
                ShowRest();
                return;
        }
    }
}
