using System.IO;
using System.Windows;
using Bolt.Shell.Core;
using Bolt.Shell.Tools;
using Bolt.Shell.Island;
using Bolt.Shell.Sense;
using Bolt.Shell.UI;
using Serilog;
using WinForms = System.Windows.Forms;

namespace Bolt.Shell;

public partial class App : Application
{
    Mutex? _single;
    SettingsStore _settings = null!;
    IslandWindow? _island;
    Remote.PhoneLink? _phones;
    SenseHub? _sense;
    MediaSense? _media;
    WinForms.NotifyIcon? _tray;
    SettingsWindow? _settingsWin;
    DevPanelWindow? _devWin;

    protected override void OnStartup(StartupEventArgs e)
    {
        Core.Tongue.English();
        _single = new Mutex(true, @"Local\Bolt.Shell", out bool first);
        if (!first) { Shutdown(); return; }

        int carried = SettingsStore.CarryOverFromMira();
        Directory.CreateDirectory(SettingsStore.DataDir);
        Log.Logger = new LoggerConfiguration()
            .MinimumLevel.Information()
            .WriteTo.File(Path.Combine(SettingsStore.DataDir, "logs", "bolt-.log"), rollingInterval: RollingInterval.Day, retainedFileCountLimit: 7)
            .CreateLogger();
        Log.Information("Bolt {Version} starting", typeof(App).Assembly.GetName().Version);
        if (carried > 0) Log.Information("Settings: copied {Count} files from the old Mira folder", carried);
        DispatcherUnhandledException += (_, ex) => { Log.Error(ex.Exception, "Unhandled UI exception"); ex.Handled = true; };

        ThemeMode = ThemeMode.Dark;
        base.OnStartup(e);

        _settings = new SettingsStore();
        _settings.Load();

        _island = new IslandWindow(_settings);
        _island.RightClicked += ShowTrayMenu;
        _sense = new SenseHub(_settings, Dispatcher, _island.ShowEvent);
        _island.DeviceChanged += (w, l) => _sense.Usb?.OnDeviceChange(w, l);
        _island.MediaRequested += OnMediaRequested;
        _island.ApplyUtilSettings();
        _island.ApplyVoiceSettings();   // Phase 6: Ctrl+Alt+Space; the agent itself starts on first use
        // Bolt Watch: "tell me when …" keeps watching with Windows events (no AI after it's made)
        void WatchSwitches(BoltSettings s) { WatchTools.Settings.Notifications = s.SenseNotifications; WatchTools.Settings.Downloads = s.UtilDownloads; }
        WatchSwitches(_settings.Current);
        _settings.Changed += WatchSwitches;
        _island.StartWatches();
        // another time zone, or a clock that is set right: .NET keeps the old zone until it's told, and reminders move along
        Microsoft.Win32.SystemEvents.TimeChanged += (_, _) => NewClock();
        Microsoft.Win32.SystemEvents.UserPreferenceChanged += (_, c) => { if (c.Category == Microsoft.Win32.UserPreferenceCategory.Locale) NewClock(); };
        // phone control: nothing runs or connects unless it's switched on in Settings
        _phones = new Remote.PhoneLink(_island);
        void PhoneSwitches(BoltSettings s) { _phones.KeepAwake = s.PhoneKeepAwake; if (!s.PhoneScreen) _phones.StopScreen(); _phones.Use(s.PhoneControl ? Remote.PhoneLink.Relay(s.PhoneRelay) : null); }
        PhoneSwitches(_settings.Current);
        BlackScreen.Changed += () => { _island?.BlackChanged(); _phones?.BlackChanged(); };
        BlackScreen.Kept += () => _phones?.BlackChanged("above");
        _settings.Changed += PhoneSwitches;
        _island.SettingsRequested += OpenSettings;   // Phase 5: start only the utilities that are on
        _island.ListOutputs = AudioOutputs.List;
        _island.SetOutput = AudioOutputs.SetDefault;
        AudioSense.Changed += (v, m) => Dispatcher.BeginInvoke(() => _island?.SetVolume(v, m));   // keeps the player's slider live
        _settings.Changed += _ => ApplyMedia();
        ApplyMedia();
        CreateTray();

        if (e.Args.Contains("--dev", StringComparer.OrdinalIgnoreCase)) OpenDevPanel();
        if (e.Args.Contains("--settings", StringComparer.OrdinalIgnoreCase)) OpenSettings();
        if (e.Args.Contains("--welcome", StringComparer.OrdinalIgnoreCase)) { OpenSettings(); _settingsWin?.ShowAi(); }   // right after installing
    }

    static void NewClock()
    {
        TimeZoneInfo.ClearCachedData();
        Log.Information("Clock or time zone changed: {Zone}", TimeZoneInfo.Local.Id);
        Watches.Rearm();
    }

    /// <summary>Phase 2: now playing. Switched off in Settings = no media session listeners at all.</summary>
    void ApplyMedia()
    {
        bool on = _settings.Current.SenseMedia;
        if (on && _media is null)
            _media = new MediaSense(m =>
            {
                if (m is not null) AudioSpectrum.Instance.SetApp(m.SessionId);   // just the followed player's sound
                AudioSpectrum.Instance.SetActive(m?.Playing == true);   // the waveform listens only while something plays
                Dispatcher.BeginInvoke(() => _island?.SetMedia(m));
            });
        else if (!on && _media is not null)
        {
            _media.Dispose(); _media = null;
            AudioSpectrum.Instance.SetActive(false);
            _island?.SetMedia(null);
            Log.Information("Media events turned off");
        }
    }

    void OnMediaRequested(MediaAction a, double seconds)
    {
        Log.Information("Media control: {Action}{Arg}", a, a == MediaAction.Seek ? $" to {seconds:0.0} s" : "");
        switch (a)
        {
            case MediaAction.PlayPause: _media?.TogglePlayPause(); break;
            case MediaAction.Next: _media?.Next(); break;
            case MediaAction.Previous: _media?.Previous(); break;
            case MediaAction.Seek: _media?.Seek(TimeSpan.FromSeconds(seconds)); break;
            case MediaAction.NextSession: _media?.NextSession(); break;
            case MediaAction.SwapSecond: _media?.SwapToSecond(); break;
            case MediaAction.OutputSettings:
                // "More…" in the output picker: everything else (pairing, volume per device) lives in Sound settings
                try { System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("ms-settings:sound") { UseShellExecute = true }); }
                catch (Exception ex) { Log.Warning(ex, "Could not open Sound settings"); }
                break;
        }
    }

    void CreateTray()
    {
        var menu = new WinForms.ContextMenuStrip();
        var talk = new WinForms.ToolStripMenuItem("Talk to Bolt", null, (_, _) => _island?.ToggleVoice()) { ShortcutKeyDisplayString = _island?.VoiceHotkeyText, Visible = _settings!.Current.Voice };
        menu.Items.Add(talk);
        menu.Items.Add("Notifications", null, (_, _) => _island?.ShowHistory());
        var dnd = new WinForms.ToolStripMenuItem("Do Not Disturb") { CheckOnClick = true, Checked = _settings!.Current.DoNotDisturb };
        dnd.CheckedChanged += (_, _) => { if (dnd.Checked != _settings!.Current.DoNotDisturb) _settings.Update(x => x.DoNotDisturb = dnd.Checked); };
        _settings.Changed += c => dnd.Checked = c.DoNotDisturb;
        menu.Items.Add(dnd);
        menu.Items.Add(new WinForms.ToolStripSeparator());
        // Phase 5 utilities (hidden while switched off in Settings)
        var timer = new WinForms.ToolStripMenuItem("Timer");
        timer.DropDownItems.Add("Set…", null, (_, _) => _island?.OpenTimerSetup());
        foreach (var m in Island.UtilRects.PresetMinutes)
        {
            int min = m;
            timer.DropDownItems.Add(min >= 60 ? $"{min / 60} hour" : $"{min} min", null, (_, _) => _island?.StartTimer(min));
        }
        var stopwatch = new WinForms.ToolStripMenuItem("Stopwatch", null, (_, _) => _island?.OpenStopwatch());
        var notes = new WinForms.ToolStripMenuItem("Notes");
        notes.DropDownItems.Add("New note…", null, (_, _) => _island?.OpenNoteEditor(null));
        notes.DropDownItems.Add("Show notes", null, (_, _) => _island?.ShowNotes());
        var clips = new WinForms.ToolStripMenuItem("Clipboard history", null, (_, _) => _island?.ShowClipboard());
        var monitor = new WinForms.ToolStripMenuItem("System monitor", null, (_, _) => _island?.ShowMonitor());
        var apps = new WinForms.ToolStripMenuItem("Apps", null, (_, _) => _island?.ShowLauncher());
        var shelf = new WinForms.ToolStripMenuItem("Shelf", null, (_, _) => _island?.ShowShelf());
        var snip = new WinForms.ToolStripMenuItem("Take a screenshot", null, (_, _) =>
        {
            try { System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("ms-screenclip:") { UseShellExecute = true }); }
            catch (Exception ex) { Log.Warning(ex, "Couldn't start Snipping Tool"); }
        });
        void ShowUtils(BoltSettings c) { timer.Visible = c.UtilTimer; stopwatch.Visible = c.UtilStopwatch; notes.Visible = c.UtilNotes; clips.Visible = c.UtilClipboard;
            monitor.Visible = c.UtilMonitor; apps.Visible = c.UtilLauncher; shelf.Visible = c.UtilShelf; snip.Visible = c.UtilScreenshots; }
        ShowUtils(_settings.Current);
        _settings.Changed += c => { ShowUtils(c); _island?.ApplyUtilSettings(); talk.Visible = c.Voice; _island?.ApplyVoiceSettings(); talk.ShortcutKeyDisplayString = _island?.VoiceHotkeyText; };
        menu.Items.Add(timer);
        menu.Items.Add(stopwatch);
        menu.Items.Add(notes);
        menu.Items.Add(clips);
        menu.Items.Add(monitor);
        menu.Items.Add(apps);
        menu.Items.Add(shelf);
        menu.Items.Add(snip);
        menu.Items.Add(new WinForms.ToolStripSeparator());
        menu.Items.Add("Settings", null, (_, _) => OpenSettings());
        menu.Items.Add("Developer preview", null, (_, _) => OpenDevPanel());
        menu.Items.Add(new WinForms.ToolStripSeparator());
        menu.Items.Add("Quit Bolt", null, (_, _) => Quit());
        _tray = new WinForms.NotifyIcon
        {
            Text = "Bolt",
            Icon = TrayIcon.Create(),
            ContextMenuStrip = menu,
            Visible = true,
        };
        _tray.MouseClick += (_, a) => { if (a.Button == WinForms.MouseButtons.Left) OpenSettings(); };
    }

    void ShowTrayMenu()
    {
        var p = WinForms.Cursor.Position;
        _tray?.ContextMenuStrip?.Show(p);
    }

    void OpenSettings()
    {
        if (_settingsWin is null)
        {
            _settingsWin = new SettingsWindow(_settings, OpenDevPanel, () => _island?.VoiceStatus() ?? "", (voice, text) => _island?.SampleVoice(voice, text) == true);
            if (_phones is not null) _settingsWin.UsePhones(_phones);
            _settingsWin.Closed += (_, _) => _settingsWin = null;
            _settingsWin.Show();
        }
        _settingsWin.Activate();
    }

    void OpenDevPanel()
    {
        if (_island is null) return;
        if (_devWin is null)
        {
            _devWin = new DevPanelWindow(_island, _settings);
            _devWin.Closed += (_, _) => _devWin = null;
            _devWin.Show();
        }
        _devWin.Activate();
    }

    void Quit()
    {
        Log.Information("Quit requested");
        BlackScreen.Leave();
        _tray!.Visible = false;
        _tray.Dispose();
        _phones?.Dispose();
        _sense?.Dispose();
        _media?.Dispose();
        AudioSpectrum.Instance.SetActive(false);
        _island?.Dispose();
        Log.CloseAndFlush();
        Shutdown();
    }
}
