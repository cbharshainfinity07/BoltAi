using System.Runtime.InteropServices;
using System.Windows.Threading;
using Bolt.Shell.Core;
using Bolt.Shell.Native;
using Serilog;
using static Bolt.Shell.Native.Win32;

namespace Bolt.Shell.Island;

/// <summary>What a click on the expanded media player asks for. Seek carries the target position in seconds.</summary>
public enum MediaAction { PlayPause, Next, Previous, Seek, NextSession, OutputSettings, SwapSecond }

/// <summary>
/// The always-on-top island overlay: a borderless, non-activating Win32 window with no redirection bitmap
/// (DirectComposition draws it). Lives on the UI thread; drawing happens on <see cref="IslandRenderer"/>'s thread.
/// Only the island's own shape takes mouse input â€” everything else on the canvas is click-through via a window region.
/// </summary>
public sealed partial class IslandWindow : IDisposable
{
    const string ClassName = "BoltIslandWindow";
    const uint WM_APP_SETTLED = WM_APP + 1, WM_APP_APPBAR = WM_APP + 2;

    readonly SettingsStore _settings;
    readonly Dispatcher _ui;
    readonly WndProc _proc;   // kept alive for the native side
    readonly IntPtr _hwnd;
    readonly IslandRenderer _renderer;
    readonly DispatcherTimer _collapseTimer, _clockTimer, _activityTimer, _pauseTimer;

    // Phase 2: media is the island's resting activity while something plays (and for a while after it pauses)
    MediaInfo? _media;
    bool _mediaActive, _mediaExpanded;
    float _vol = -1; bool _muted, _volDrag;   // default output level for the player's slider (-1 = not known yet)
    static readonly TimeSpan PausedLinger = TimeSpan.FromSeconds(30);
    public event Action<MediaAction, double>? MediaRequested;
    /// <summary>Lists the output devices for the picker (set by the app).</summary>
    public Func<IReadOnlyList<AudioOutput>>? ListOutputs { get; set; }
    /// <summary>Switches the default output device; returns false if Windows refused.</summary>
    public Func<string, bool>? SetOutput { get; set; }

    IslandContent _content = IslandContent.For(IslandStateId.Idle, DateTime.Now);
    bool _hover, _pressed, _tracking, _fullscreenHidden, _appBar, _clickArmed;
    bool _away;                 // slid up: a window is under the notch and Bolt has nothing to say
    bool _gone;                 // and it has arrived there: a ticking timer or new song must not take clicks again
    Sense.UnderNotch? _under;
    long _hoverAt;   // since when the pointer is over the island: a stray click on a browser tab under it is quick
    float _dpi = 96;
    int _pxW, _pxH;
    (double L, double T, double R, double B)? _regionBox;
    int _seq;
    long _eventTs;              // Stopwatch ticks of the system event currently on screen (0 = none)
    string _eventLabel = "";
    bool _expireOnLeave;
    readonly Dictionary<long, string> _pendingLatency = new();

    public bool SlowMotion { get; set; }
    public MotionParams? MotionOverride { get; set; }
    public IslandStateId State => _content.Id;

    public event Action<FrameStats>? FrameStatsMeasured;
    public event Action<IslandStateId>? StateChanged;
    /// <summary>A system event reached the screen: label, milliseconds from Windows' notification to the first presented frame.</summary>
    public event Action<string, double>? EventShown;
    /// <summary>Raw WM_DEVICECHANGE (UI thread; lParam is only valid during the call).</summary>
    public event Action<IntPtr, IntPtr>? DeviceChanged;

    public IslandWindow(SettingsStore settings)
    {
        _settings = settings;
        _ui = Dispatcher.CurrentDispatcher;
        MessageSound.Busy = () => VoiceActive;
        _proc = WindowProc;

        var wc = new WNDCLASSEX
        {
            cbSize = Marshal.SizeOf<WNDCLASSEX>(),
            lpfnWndProc = Marshal.GetFunctionPointerForDelegate(_proc),
            hInstance = GetModuleHandle(null),
            hCursor = LoadCursor(IntPtr.Zero, IDC_ARROW),
            lpszClassName = ClassName,
        };
        RegisterClassEx(ref wc);

        _hwnd = CreateWindowEx(WS_EX_TOPMOST | WS_EX_TOOLWINDOW | WS_EX_NOACTIVATE | WS_EX_NOREDIRECTIONBITMAP,
            ClassName, "Bolt", WS_POPUP, 0, 0, 1, 1, IntPtr.Zero, IntPtr.Zero, wc.hInstance, IntPtr.Zero);
        if (_hwnd == IntPtr.Zero) throw new InvalidOperationException($"CreateWindowEx failed: {Marshal.GetLastWin32Error()}");

        Place();
        _renderer = new IslandRenderer(_hwnd, _pxW, _pxH, _dpi);
        _renderer.Settled += (s, seq) =>
        {
            PostMessage(_hwnd, WM_APP_SETTLED, seq, IntPtr.Zero);
            _ui.BeginInvoke(() => FrameStatsMeasured?.Invoke(s));
        };
        _renderer.EventPresented += (ts, ms) => _ui.BeginInvoke(() =>
        {
            if (!_pendingLatency.Remove(ts, out var label)) return;
            Log.Information("Event on screen in {Ms:0.0} ms: {Label}", ms, label);
            EventShown?.Invoke(label, ms);
        });

        _collapseTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(settings.Current.CollapseDelaySeconds) };
        _collapseTimer.Tick += (_, _) =>
        {
            _collapseTimer.Stop();
            if (_hover) return;
            if (IsTransient(_content.Id) || _content.Id is IslandStateId.MediaExpanded or IslandStateId.MediaOutputs || IsUtilOpen(_content.Id)) ShowRest();
        };
        _pauseTimer = new DispatcherTimer { Interval = PausedLinger };
        _pauseTimer.Tick += (_, _) =>
        {
            _pauseTimer.Stop();
            if (_media?.Playing == true) return;
            if (_hover || _content.Id is IslandStateId.MediaExpanded or IslandStateId.MediaOutputs) { _pauseTimer.Start(); return; }   // you're using it
            _mediaActive = false;
            if (_content.Id is IslandStateId.MediaCompact or IslandStateId.TimerCompact or IslandStateId.StopwatchCompact or IslandStateId.ShelfCompact) ShowRest();
        };
        _activityTimer = new DispatcherTimer();
        _activityTimer.Tick += (_, _) =>
        {
            _activityTimer.Stop();
            if (_eventTs == 0) return;
            if (_hover) _expireOnLeave = true;   // you're looking at it: wait until the pointer leaves
            else ShowRest();
        };
        _clockTimer = new DispatcherTimer();
        _clockTimer.Tick += (_, _) => { if (_content.Id == IslandStateId.Clock) { _content = IslandContent.For(IslandStateId.Clock, DateTime.Now); Push(); ArmClock(); } };

        settings.Changed += _ => { _collapseTimer.Interval = TimeSpan.FromSeconds(settings.Current.CollapseDelaySeconds); UpdateAppBar(); Push(); };
        UpdateAppBar();
        // a moment after the start, so you see that Bolt is there before it makes room
        var look = new DispatcherTimer { Interval = TimeSpan.FromSeconds(4) };
        look.Tick += (_, _) => { look.Stop(); _under = new Sense.UnderNotch(Spot); _under.Changed += Push; };
        look.Start();

        SetWindowPos(_hwnd, HWND_TOPMOST, 0, 0, 0, 0, SWP_NOACTIVATE | 0x1 | 0x2 | SWP_SHOWWINDOW);  // NOSIZE|NOMOVE
        Push();
        Log.Information("Island window created at {Dpi} dpi, {W}x{H}px", _dpi, _pxW, _pxH);
    }

    // ------------------------------------------------------------------ state
    public void Show(IslandStateId id)
    {
        _eventTs = 0; _expireOnLeave = false; _activityTimer.Stop();
        _content = IslandContent.For(id, DateTime.Now);
        if (id == IslandStateId.Clock) ArmClock(); else _clockTimer.Stop();
        Push();
        StateChanged?.Invoke(id);
    }

    /// <summary>Recent notifications on the island (from a notification card or the tray menu).</summary>
    public void ShowHistory()
    {
        _eventTs = 0; _activityTimer.Stop(); _clockTimer.Stop();
        _mediaExpanded = false;
        _content = IslandContent.ForHistory(Sense.NotifySense.History);
        _expireOnLeave = _hover;   // opened by a click: stays until the pointer leaves
        Push(); StateChanged?.Invoke(_content.Id);
        if (!_hover) { _activityTimer.Interval = TimeSpan.FromSeconds(6); _activityTimer.Start(); }   // opened from the tray: hide after a while
    }

    /// <summary>Click in the history list: "Clear" empties it; anywhere else closes it.</summary>
    void ClickHistory(float x, float y)
    {
        int n = Math.Min(IslandContent.MaxOutputRows, _content.History?.Count ?? 0);
        var d = IslandSpec.Dims(ShapeKind.Expanded, _content.ExpandedH, _settings.Current.Placement, false, false);
        var r = OutputRects.For((float)(IslandSpec.CanvasW / 2 - d.W / 2), (float)d.Top, (float)d.W, (float)d.H, n);
        if (n > 0 && x >= r.More.X - 4 && x <= r.More.X + r.More.W + 4 && y >= r.More.Y - 4 && y <= r.More.Y + r.More.H + 4)
        {
            Sense.NotifySense.ClearHistory();
            Log.Information("Notification history cleared");
            _content = IslandContent.ForHistory([]);
            Push();
            return;
        }
        ShowRest();
    }

    /// <summary>
    /// Show a real system event. Rules (from the design draft): one card at a time — a new event replaces the
    /// current one with the content morph; a repeat of the same kind updates in place and restarts the hide timer;
    /// hovering pauses auto-hide; events are brief and hand back to idle.
    /// </summary>
    public void ShowEvent(Sense.SenseEvent e)
    {
        if (_ai) { Log.Debug("Event {Label} held back: a voice session has the island", e.Label); return; }
        if (e.Content.Id == IslandStateId.Volume && _content.Id is IslandStateId.MediaExpanded or IslandStateId.MediaOutputs)
        {
            SetVolume((float)e.Content.Value, e.Content.Flag);   // the open player's slider shows it
            return;
        }
        _clockTimer.Stop(); _collapseTimer.Stop();
        _expireOnLeave = false;
        _mediaExpanded = false;
        // a small pill takes the island while media moves into the second-activity bubble (Apple's split island)
        _content = _mediaActive && _media is { } m && e.Content.Kind == ShapeKind.Compact
            ? e.Content with { Split = true, Media = m }
            : ActiveUtil() is { } u && e.Content.Kind == ShapeKind.Compact
                ? e.Content with { Split = true, Util = u }
                : e.Content;
        _eventTs = e.Timestamp;
        _eventLabel = e.Label;
        _pendingLatency[e.Timestamp] = e.Label;
        if (_pendingLatency.Count > 32) _pendingLatency.Remove(_pendingLatency.Keys.Min());
        Push();
        _activityTimer.Interval = e.Duration;
        _activityTimer.Stop(); _activityTimer.Start();
        StateChanged?.Invoke(e.Content.Id);
    }

    static bool IsTransient(IslandStateId id) => id == IslandStateId.Clock || id >= IslandStateId.Charging;

    /// <summary>Back to the resting state: the media player (compact) if something is playing, otherwise idle.</summary>
    void ShowRest()
    {
        if (_ai) return;   // a voice session owns the island until it ends
        _eventTs = 0; _expireOnLeave = false; _activityTimer.Stop(); _clockTimer.Stop();
        _mediaExpanded = false;
        _content = RingCard() is { } ring ? ring                                       // an alarm or a finished timer
            : _mediaActive && _media is { } m ? Player(m, false)
            : ActiveUtil() is { } u ? IslandContent.ForUtil(u, false)
            : ShelfRest() ?? IslandContent.For(IslandStateId.Idle, DateTime.Now);
        Push();
        StateChanged?.Invoke(_content.Id);
    }

    /// <summary>New now-playing data from Windows media sessions (null = no session).</summary>
    public void SetMedia(MediaInfo? m)
    {
        bool wasPlaying = _media?.Playing == true;
        _media = m;
        NoteArtists(m);
        if (m is null) { _mediaActive = false; _pauseTimer.Stop(); }
        else if (m.Playing) { _mediaActive = true; _pauseTimer.Stop(); }
        else if (_mediaActive && wasPlaying) { _pauseTimer.Stop(); _pauseTimer.Start(); }   // paused: linger, then rest

        switch (_content.Id)
        {
            case IslandStateId.MediaOutputs:
                if (m is null) ShowRest();
                else { _content = _content with { Media = m }; Push(); }
                break;
            case IslandStateId.MediaCompact or IslandStateId.MediaExpanded:
                if (m is null || (!_mediaActive && !_mediaExpanded)) ShowRest();
                else { _content = Player(m, _mediaExpanded); Push(); }
                break;
            case IslandStateId.Idle or IslandStateId.TimerCompact or IslandStateId.StopwatchCompact or IslandStateId.ShelfCompact:
                if (_mediaActive) ShowRest();
                break;
            default:
                if (_content.Split && _content.Media is not null)   // media in the second-activity bubble
                {
                    _content = m is not null && _mediaActive ? _content with { Media = m } : _content with { Split = false, Media = null };
                    Push();
                }
                break;
        }
    }

    /// <summary>The player (compact or expanded); the expanded one carries the volume slider (Value = level, Flag = muted).</summary>
    IslandContent Player(MediaInfo m, bool expanded)
    {
        var c = IslandContent.ForMedia(m, expanded);
        if (expanded) return c with { Value = _vol, Flag = _muted };
        if (ActiveUtil() is { } u) return c with { Split = true, Util = u };   // a running timer / stopwatch takes the bubble
        // two players at once: the island splits, the other one in the bubble (like Apple's two activities)
        return m.Other is not null ? c with { Split = true } : c;
    }

    /// <summary>The default output's level or mute changed (volume keys, another app, or Bolt itself).</summary>
    public void SetVolume(float level, bool muted)
    {
        if (_volDrag) return;   // the slider under the finger wins until it's let go
        if (Math.Abs(level - _vol) < 0.001f && muted == _muted) return;
        _vol = level; _muted = muted;
        if (_content.Id == IslandStateId.MediaExpanded) { _content = _content with { Value = _vol, Flag = _muted }; Push(); }
    }

    MediaRects PlayerRects()
    {
        var d = IslandSpec.Dims(ShapeKind.Expanded, 160, _settings.Current.Placement, false, false);
        return MediaRects.For((float)(IslandSpec.CanvasW / 2 - d.W / 2), (float)d.Top, (float)d.W, (float)d.H);
    }

    /// <summary>Slider position → level; raising it from muted unmutes, like Windows' own slider.</summary>
    void DragVolume(float x)
    {
        var bar = PlayerRects().VolBar;
        float f = Math.Clamp((x - bar.X) / bar.W, 0, 1);
        bool unmute = _muted && f > 0;
        _vol = f; if (unmute) _muted = false;
        Sense.VolumeControl.Set(f, unmute ? false : null);
        _content = _content with { Value = _vol, Flag = _muted }; Push();
    }

    void StepVolume(float delta)
    {
        if (_vol < 0) return;
        float f = Math.Clamp(_vol + delta, 0, 1);
        bool unmute = _muted && delta > 0;
        _vol = f; if (unmute) _muted = false;
        Sense.VolumeControl.Set(f, unmute ? false : null);
        _content = _content with { Value = _vol, Flag = _muted }; Push();
    }

    /// <summary>Reads the current level when the player opens (in case the volume sense is off).</summary>
    async void RefreshVolume()
    {
        var v = await Sense.VolumeControl.GetAsync();
        if (v is { } x) SetVolume(x.Level, x.Muted);
    }

    /// <summary>Click on the expanded player. Returns false if the click wasn't on a control.</summary>
    bool ClickMedia(float x, float y)
    {
        if (_media is not { } m) return false;
        var r = PlayerRects();
        Log.Debug("Player click at {X:0},{Y:0} DIP", x, y);
        static bool In(Box b, float x, float y, float grow = 6) => x >= b.X - grow && x <= b.X + b.W + grow && y >= b.Y - grow && y <= b.Y + b.H + grow;

        if (In(r.Play, x, y)) { if (m.CanPlayPause) MediaRequested?.Invoke(MediaAction.PlayPause, 0); return true; }
        if (In(r.Prev, x, y, 10)) { if (m.CanPrev) MediaRequested?.Invoke(MediaAction.Previous, 0); return true; }
        if (In(r.Next, x, y, 10)) { if (m.CanNext) MediaRequested?.Invoke(MediaAction.Next, 0); return true; }
        if (In(r.Bar with { Y = r.Bar.Y - 6, H = 17 }, x, y, 3))
        {
            if (m.CanSeek)
            {
                double f = Math.Clamp((x - r.Bar.X) / r.Bar.W, 0, 1);
                MediaRequested?.Invoke(MediaAction.Seek, f * m.Duration.TotalSeconds);
                // show the new position right away; the app's own timeline event confirms it
                _media = m with { Position = TimeSpan.FromSeconds(f * m.Duration.TotalSeconds), PositionTs = System.Diagnostics.Stopwatch.GetTimestamp() };
                _content = Player(_media, true); Push();
            }
            return true;
        }
        if (In(r.List, x, y, 8)) { if (m.SessionCount > 1) MediaRequested?.Invoke(MediaAction.NextSession, 0); return true; }
        if (In(r.Output, x, y, 8)) { OpenOutputs(m); return true; }
        if (_vol >= 0 && In(r.Vol with { W = 18 }, x, y, 5))   // the small speaker: mute / unmute
        {
            _muted = !_muted;
            Sense.VolumeControl.SetMute(_muted);
            _content = _content with { Value = _vol, Flag = _muted }; Push();
            return true;
        }
        if (In(r.Vol, x, y, 4)) return true;   // the slider itself is handled on press/drag
        return false;
    }

    /// <summary>The output icon morphs the player into a list of output devices.</summary>
    void OpenOutputs(MediaInfo m)
    {
        var outs = ListOutputs?.Invoke() ?? [];
        Log.Information("Output picker: {Count} device(s)", outs.Count);
        _content = IslandContent.ForOutputs(m, outs);
        Push(); StateChanged?.Invoke(_content.Id);
    }

    /// <summary>Click in the output picker: a device switches to it; back (or anywhere else) returns to the player.</summary>
    void ClickOutputs(float x, float y)
    {
        var outs = _content.Outputs ?? [];
        int n = Math.Min(IslandContent.MaxOutputRows, outs.Count);
        var d = IslandSpec.Dims(ShapeKind.Expanded, _content.ExpandedH, _settings.Current.Placement, false, false);
        var r = OutputRects.For((float)(IslandSpec.CanvasW / 2 - d.W / 2), (float)d.Top, (float)d.W, (float)d.H, n);
        static bool In(Box b, float x, float y, float grow = 2) => x >= b.X - grow && x <= b.X + b.W + grow && y >= b.Y - grow && y <= b.Y + b.H + grow;

        if (In(r.More, x, y, 4)) { MediaRequested?.Invoke(MediaAction.OutputSettings, 0); BackToPlayer(); return; }
        for (int i = 0; i < n; i++)
        {
            if (!In(r.Rows[i], x, y, 1)) continue;
            var o = outs[i];
            if (!o.IsDefault)
            {
                bool ok = SetOutput?.Invoke(o.Id) ?? false;
                Log.Information("Output switched to {Name}: {Result}", o.Name, ok ? "ok" : "refused by Windows");
            }
            BackToPlayer();
            return;
        }
        BackToPlayer();
    }

    void BackToPlayer()
    {
        if (_media is not { } m) { ShowRest(); return; }
        _mediaExpanded = true;
        _content = Player(m, true);
        Push(); StateChanged?.Invoke(_content.Id);
    }

    /// <summary>Re-sends the current request (after settings or motion changes).</summary>
    public void Refresh() => Push();

    void ArmClock()
    {
        var now = DateTime.Now;
        _clockTimer.Interval = TimeSpan.FromSeconds(60 - now.Second) - TimeSpan.FromMilliseconds(now.Millisecond) + TimeSpan.FromMilliseconds(30);
        _clockTimer.Start();
    }

    void Push()
    {
        var set = _settings.Current;
        var motion = MotionOverride ?? MotionParams.For(set.Motion);
        _content = WithWatch(_content) with { Live = _phoneHere is not null };
        bool away = set.MakeRoom && _under?.Covered == true && !_ai && _content.Id is IslandStateId.Idle or IslandStateId.MediaCompact
            or IslandStateId.TimerCompact or IslandStateId.StopwatchCompact or IslandStateId.ShelfCompact;
        if (away && !_away) _hover = _pressed = _clickArmed = false;
        _away = away;
        PlaceDot();
        _renderer?.Submit(new RenderRequest(++_seq, _content, set.Placement, _hover, _pressed, motion, SlowMotion, !ClientAreaAnimationEnabled(), _eventTs, away));
        UpdateRegion(settled: false);
    }

    // ------------------------------------------------------------------ geometry
    void Place()
    {
        var mon = MonitorFromPoint(new POINT(), MONITOR_DEFAULTTOPRIMARY);
        var mi = new MONITORINFO { cbSize = Marshal.SizeOf<MONITORINFO>() };
        GetMonitorInfo(mon, ref mi);
        GetDpiForMonitor(mon, 0, out uint dpiX, out _);
        _dpi = dpiX == 0 ? 96 : dpiX;
        float k = _dpi / 96f;
        _pxW = (int)Math.Ceiling(IslandSpec.CanvasW * k);
        _pxH = (int)Math.Ceiling(IslandSpec.CanvasH * k);
        int monW = mi.rcMonitor.Right - mi.rcMonitor.Left;
        int x = mi.rcMonitor.Left + (monW - _pxW) / 2;
        SetWindowPos(_hwnd, HWND_TOPMOST, x, mi.rcMonitor.Top, _pxW, _pxH, SWP_NOACTIVATE);
        _renderer?.Resize(_pxW, _pxH, _dpi);
        UpdateRegion(settled: true);
    }

    /// <summary>Where the resting notch sits (with music or a timer in it, its widest), in screen pixels.</summary>
    (int, int, int, int) Spot()
    {
        var d = IslandSpec.Dims(ShapeKind.Compact, 0, _settings.Current.Placement, false, false);
        GetWindowRect(_hwnd, out var r);
        double k = _dpi / 96.0, cx = r.Left + _pxW / 2.0, half = (d.W / 2 + d.Shoulder) * k, bubble = _content.Split ? (IslandSpec.BubbleGap + IslandSpec.Minimal) * k : 0;
        return ((int)(cx - half), r.Top, (int)(cx + half + bubble), r.Top + (int)((d.Top + d.H) * k));
    }

    /// <summary>
    /// Input region. Windows also clips drawing to it (with hard, aliased edges), so while anything is moving it must
    /// cover every shape since the island last came to rest, plus room for spring overshoot and stretch.
    /// Once the latest request has settled it shrinks to the island's own bounds, so the rest of the canvas is click-through.
    /// </summary>
    void UpdateRegion(bool settled)
    {
        _gone = _away && (settled || _gone);
        if (_gone)
        {
            _regionBox = null;
            SetWindowRgn(_hwnd, CreateRectRgn(0, 0, 0, 0), false);   // every click goes to the window underneath
            return;
        }
        var set = _settings.Current;
        var d = IslandSpec.Dims(_content.Kind, _content.ExpandedH, set.Placement, _hover, _content.Split);
        double cx = IslandSpec.CanvasW / 2;
        double right = cx + d.W / 2 + d.Shoulder + (_content.Split ? IslandSpec.BubbleGap + d.Bubble : 0);
        var exact = (L: cx - d.W / 2 - d.Shoulder, T: 0.0, R: right, B: d.Top + d.H);

        if (settled)
            _regionBox = (exact.L - 2, 0, exact.R + 2, exact.B + 2);
        else
        {
            const double m = 40;   // overshoot + velocity stretch headroom
            var b = _regionBox ?? exact;
            _regionBox = (Math.Min(b.L, exact.L - m), 0, Math.Max(b.R, exact.R + m), Math.Max(b.B, exact.B + m));
        }

        float k = _dpi / 96f;
        var r = _regionBox.Value;
        var rgn = CreateRectRgn((int)Math.Floor(Math.Max(0, r.L) * k), 0,
            (int)Math.Ceiling(Math.Min(IslandSpec.CanvasW, r.R) * k), (int)Math.Ceiling(Math.Min(IslandSpec.CanvasH, r.B) * k));
        SetWindowRgn(_hwnd, rgn, false);   // the system owns rgn now
    }

    // ------------------------------------------------------------------ full screen
    void UpdateAppBar()
    {
        bool want = _settings.Current.HideInFullscreen;
        if (want == _appBar) { if (!want) SetFullscreenHidden(false); return; }
        var abd = new APPBARDATA { cbSize = Marshal.SizeOf<APPBARDATA>(), hWnd = _hwnd, uCallbackMessage = WM_APP_APPBAR };
        SHAppBarMessage(want ? ABM_NEW : ABM_REMOVE, ref abd);
        _appBar = want;
        if (!want) SetFullscreenHidden(false);
    }

    static readonly HashSet<string> ShellClasses = ["Progman", "WorkerW", "Shell_TrayWnd", "Shell_SecondaryTrayWnd"];

    bool ForegroundCoversMonitor()
    {
        var fg = GetForegroundWindow();
        if (fg == IntPtr.Zero) return false;
        string cls = ClassOf(fg);
        GetWindowThreadProcessId(fg, out uint pid);
        if (ShellClasses.Contains(cls) || pid == (uint)Environment.ProcessId) return false;
        var mi = new MONITORINFO { cbSize = Marshal.SizeOf<MONITORINFO>() };
        if (!GetMonitorInfo(MonitorFromWindow(fg, MONITOR_DEFAULTTOPRIMARY), ref mi) || !GetWindowRect(fg, out var r)) return false;
        bool covers = r.Left <= mi.rcMonitor.Left && r.Top <= mi.rcMonitor.Top && r.Right >= mi.rcMonitor.Right && r.Bottom >= mi.rcMonitor.Bottom;
        if (!covers) Log.Information("Ignored full-screen notice; foreground {Class} doesn't cover the monitor", cls);
        return covers;
    }

    void SetFullscreenHidden(bool hidden)
    {
        if (hidden == _fullscreenHidden) return;
        _fullscreenHidden = hidden;
        PlaceDot();
        ShowWindow(_hwnd, hidden ? SW_HIDE : SW_SHOWNOACTIVATE);
        if (!hidden) SetWindowPos(_hwnd, HWND_TOPMOST, 0, 0, 0, 0, SWP_NOACTIVATE | 0x1 | 0x2);
        Log.Information("Full-screen app {State}; island {Vis}", hidden ? "opened" : "closed", hidden ? "hidden" : "shown");
    }

    // ------------------------------------------------------------------ input
    IntPtr WindowProc(IntPtr hwnd, uint msg, IntPtr w, IntPtr l)
    {
        try
        {
            if (_away && msg is (WM_MOUSEMOVE or WM_LBUTTONDOWN or WM_LBUTTONUP or WM_RBUTTONUP or WM_MOUSEWHEEL)) return IntPtr.Zero;   // on its way out
            switch (msg)
            {
                case WM_MOUSEACTIVATE:
                    return MA_NOACTIVATE;

                case WM_SETCURSOR:
                    SetCursor(LoadCursor(IntPtr.Zero, IDC_HAND));
                    return 1;

                case WM_MOUSEMOVE:
                    if (!_tracking)
                    {
                        var tme = new TRACKMOUSEEVENT { cbSize = Marshal.SizeOf<TRACKMOUSEEVENT>(), dwFlags = TME_LEAVE, hwndTrack = hwnd };
                        _tracking = TrackMouseEvent(ref tme);
                    }
                    if (!_hover) { _hover = true; _hoverAt = Environment.TickCount64; _collapseTimer.Stop(); Push(); }
                    if (_volDrag) DragVolume((short)((long)l & 0xFFFF) / (_dpi / 96f));
                    else if (_dragPath is not null && ((long)w & 1) != 0) MaybeStartDrag((short)((long)l & 0xFFFF), (short)(((long)l >> 16) & 0xFFFF));
                    return IntPtr.Zero;

                case WM_MOUSEWHEEL:
                    if (_content.Id == IslandStateId.TimerSetup)
                        WheelTimer((short)(((long)w >> 16) & 0xFFFF));
                    else if (_content.Id is IslandStateId.ClipHistory or IslandStateId.Notes or IslandStateId.Watching)
                        WheelList((short)(((long)w >> 16) & 0xFFFF));
                    else if (_content.Id == IslandStateId.MediaExpanded)
                        StepVolume((short)(((long)w >> 16) & 0xFFFF) / 120f * 0.02f);   // one notch = 2%
                    return IntPtr.Zero;

                case WM_CAPTURECHANGED:
                    if (_volDrag) { _volDrag = false; if (!_hover) _collapseTimer.Start(); }
                    return IntPtr.Zero;

                case WM_MOUSELEAVE:
                    _tracking = false;
                    _hover = false; _pressed = false; _clickArmed = false;
                    Push();
                    if (!_volDrag && (_content.Id is IslandStateId.Clock or IslandStateId.MediaExpanded or IslandStateId.MediaOutputs || IsUtilOpen(_content.Id) || _expireOnLeave)) _collapseTimer.Start();
                    return IntPtr.Zero;

                case WM_LBUTTONDOWN:
                    _clickArmed = true;
                    _dragPath = null;
                    if (_content.Id is IslandStateId.Shelf or IslandStateId.FileSaved)
                    {
                        _dragX = (short)((long)l & 0xFFFF); _dragY = (short)(((long)l >> 16) & 0xFFFF);
                        _dragPath = FileAt(_dragX / (_dpi / 96f), _dragY / (_dpi / 96f));
                    }
                    if (_content.Id == IslandStateId.MediaExpanded && _vol >= 0)
                    {
                        float k0 = _dpi / 96f;
                        float px = (short)((long)l & 0xFFFF) / k0, py = (short)(((long)l >> 16) & 0xFFFF) / k0;
                        var vb = PlayerRects().VolBar;
                        if (px >= vb.X - 6 && px <= vb.X + vb.W + 6 && py >= vb.Y - 8 && py <= vb.Y + vb.H + 8)
                        {
                            _volDrag = true; _clickArmed = false;
                            SetCapture(hwnd);   // keep following the drag past the island's edge
                            DragVolume(px);
                            return IntPtr.Zero;
                        }
                    }
                    // the expanded player has its own buttons; don't squeeze the whole island under them
                    if (_content.Id is not (IslandStateId.MediaExpanded or IslandStateId.MediaOutputs or IslandStateId.NotifyHistory or IslandStateId.Clock or IslandStateId.Shelf) && !IsUtilOpen(_content.Id)) { _pressed = true; Push(); }
                    return IntPtr.Zero;

                case WM_LBUTTONUP:
                    if (_volDrag) { ReleaseCapture(); return IntPtr.Zero; }   // WM_CAPTURECHANGED ends the drag
                    _dragPath = null;
                    if (_clickArmed)
                    {
                        _clickArmed = false;
                        bool wasPressed = _pressed;
                        _pressed = false;
                        float k = _dpi / 96f;
                        float mx = (short)((long)l & 0xFFFF) / k, my = (short)(((long)l >> 16) & 0xFFFF) / k;
                        if (_content.Split && _content.Watch is not null && mx > IslandSpec.CanvasW / 2 + IslandSpec.Dims(_content.Kind, _content.ExpandedH, _settings.Current.Placement, _hover, false).W / 2)
                            ShowWatches();   // the bubble holds Bolt Watch
                        else if (_content.Live && (_content.Id == IslandStateId.Idle || _content.Kind == ShapeKind.Compact && Math.Abs(mx - IslandSpec.CanvasW / 2) < 26))
                            ShowPhone(true);   // the red dot
                        else switch (_content.Id)
                        {
                            case IslandStateId.MediaExpanded:
                                if (!ClickMedia(mx, my)) ShowRest();   // elsewhere on the player: collapse
                                break;
                            case IslandStateId.MediaOutputs:
                                ClickOutputs(mx, my);
                                break;
                            case IslandStateId.Notification:
                                ShowHistory();   // a notification card opens the recent list
                                break;
                            case IslandStateId.NotifyHistory:
                                ClickHistory(mx, my);
                                break;
                            case IslandStateId.MediaCompact when _content.Split && mx > IslandSpec.CanvasW / 2 + IslandSpec.Dims(ShapeKind.Compact, 0, _settings.Current.Placement, false, true).W / 2:
                                if (_content.Util is not null) OpenUtil();   // the bubble holds the timer / stopwatch
                                else MediaRequested?.Invoke(MediaAction.SwapSecond, 0);   // the bubble: swap the two players
                                break;
                            case IslandStateId.Clock:
                                ShowRest();
                                break;
                            case IslandStateId.TimerCompact or IslandStateId.StopwatchCompact:
                                OpenUtil();
                                break;
                            case IslandStateId.ClipHistory or IslandStateId.Notes:
                                ClickList(mx, my);
                                break;
                            case IslandStateId.PhoneControl:
                                ClickPhone(mx, my);
                                break;
                            case IslandStateId.Watching:
                                ClickWatches(mx, my);
                                break;
                            case IslandStateId.Launcher:
                                ClickLauncher(mx, my);
                                break;
                            case IslandStateId.Shelf:
                                ClickShelf(mx, my);
                                break;
                            case IslandStateId.ShelfCompact:
                                ShowShelf();
                                break;
                            case IslandStateId.FileSaved:
                                ClickFile(mx, my);
                                break;
                            case IslandStateId.Downloading:
                                OpenDownloads(); ShowRest();
                                break;
                            case IslandStateId.DropZone:
                                break;
                            case >= IslandStateId.AiWake and <= IslandStateId.AiCancelled:
                                ClickAi(mx, my);
                                break;
                            case IslandStateId.TimerSetup or IslandStateId.TimerExpanded or IslandStateId.StopwatchExpanded or IslandStateId.TimerDone:
                                ClickUtil(mx, my);
                                break;
                            case IslandStateId.MediaCompact when _media is { } m:
                                _mediaExpanded = true; RefreshVolume();
                                _content = Player(m, true);
                                Push(); StateChanged?.Invoke(_content.Id);
                                break;
                            case IslandStateId.Idle:
                                Show(IslandStateId.Clock);   // real time and date
                                break;
                            default:
                                ShowRest();   // clock or a system event: dismiss
                                break;
                        }
                        if (wasPressed && _content.Id == IslandStateId.MediaExpanded) Push();
                    }
                    return IntPtr.Zero;

                case WM_HOTKEY:
                    if ((int)w == HotkeyId) ToggleVoice();
                    return IntPtr.Zero;

                case WM_CLIPBOARDUPDATE:
                    Clips.OnUpdate();
                    return IntPtr.Zero;

                case WM_RBUTTONUP:
                    RightClicked?.Invoke();
                    return IntPtr.Zero;

                case WM_APP_SETTLED:
                    if ((int)w == _seq) UpdateRegion(settled: true);   // ignore a settle from an older request
                    return IntPtr.Zero;

                case WM_APP_APPBAR:
                    // Windows sends this for things that aren't real full-screen apps too (the desktop taking focus,
                    // capture overlays), so confirm it against the foreground window before hiding.
                    if ((int)w == ABN_FULLSCREENAPP) SetFullscreenHidden(l != IntPtr.Zero && _settings.Current.HideInFullscreen && ForegroundCoversMonitor());
                    return IntPtr.Zero;

                case WM_DPICHANGED:
                case WM_DISPLAYCHANGE:
                    Place();
                    Push();
                    return IntPtr.Zero;

                case WM_DEVICECHANGE:
                    DeviceChanged?.Invoke(w, l);
                    break;

                case WM_SETTINGCHANGE:
                    Push();   // e.g. "Show animations in Windows" toggled
                    break;
            }
        }
        catch (Exception ex) { Log.Error(ex, "Island window message {Msg:X} failed", msg); }
        return DefWindowProc(hwnd, msg, w, l);
    }

    public event Action? RightClicked;

    public void Dispose()
    {
        if (_appBar)
        {
            var abd = new APPBARDATA { cbSize = Marshal.SizeOf<APPBARDATA>(), hWnd = _hwnd };
            SHAppBarMessage(ABM_REMOVE, ref abd);
        }
        _phoneDot?.Close();
        _under?.Dispose();
        DisposeVoice();
        _renderer.Dispose();
        DestroyWindow(_hwnd);
    }
}
