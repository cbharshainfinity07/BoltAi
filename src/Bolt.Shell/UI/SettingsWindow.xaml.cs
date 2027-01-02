using System.Windows;
using System.Windows.Controls;
using Bolt.Shell.Core;

namespace Bolt.Shell.UI;

public partial class SettingsWindow : Window
{
    readonly SettingsStore _store;
    readonly Action _openDev;
    readonly Func<string>? _voiceStatus;
    readonly Func<string, string, bool>? _sayWith;
    bool _loading = true;

    /// <summary>Opens at the place for the Groq key (the installer does this once).</summary>
    public void ShowAi() => Dispatcher.BeginInvoke(() =>
    {
        Scroller.ScrollToVerticalOffset(Scroller.VerticalOffset + AiTitle.TranslatePoint(new Point(), Scroller).Y - 16);
        GroqKeyBox.Focus();
    }, System.Windows.Threading.DispatcherPriority.Loaded);

    public SettingsWindow(SettingsStore store, Action openDev, Func<string>? voiceStatus = null, Func<string, string, bool>? sayWith = null)
    {
        _sayWith = sayWith;
        InitializeComponent();
        _store = store;
        _openDev = openDev;
        _voiceStatus = voiceStatus;
        var s = store.Current;
        MacMode.IsChecked = s.Placement == PlacementMode.MacNotch;
        IslandMode.IsChecked = s.Placement == PlacementMode.Island;
        foreach (ComboBoxItem item in MotionBox.Items)
            if ((string)item.Tag == s.Motion.ToString()) MotionBox.SelectedItem = item;
        HideFs.IsChecked = s.HideInFullscreen;
        MakeRoomBox.IsChecked = s.MakeRoom;
        CollapseSlider.Value = s.CollapseDelaySeconds;
        CollapseText.Text = $"{s.CollapseDelaySeconds:0.0} s";
        PathText.Text = $"Settings and logs: {SettingsStore.DataDir}";
        SenseBattery.IsChecked = s.SenseBattery; SenseVolume.IsChecked = s.SenseVolume; SenseBrightness.IsChecked = s.SenseBrightness;
        SenseNetwork.IsChecked = s.SenseNetwork; SenseBluetooth.IsChecked = s.SenseBluetooth; SenseUsb.IsChecked = s.SenseUsb;
        SenseMedia.IsChecked = s.SenseMedia;
        SenseNotifications.IsChecked = s.SenseNotifications; Dnd.IsChecked = s.DoNotDisturb; MessageSound.IsChecked = s.MessageSound; ShowMessageSound();
        UtilTimer.IsChecked = s.UtilTimer; UtilStopwatch.IsChecked = s.UtilStopwatch;
        UtilNotes.IsChecked = s.UtilNotes; UtilClipboard.IsChecked = s.UtilClipboard;
        UtilMonitor.IsChecked = s.UtilMonitor; UtilLauncher.IsChecked = s.UtilLauncher;
        UtilShelf.IsChecked = s.UtilShelf; UtilDownloads.IsChecked = s.UtilDownloads; UtilScreenshots.IsChecked = s.UtilScreenshots; UtilCalendar.IsChecked = s.UtilCalendar;
        CalendarStatus.Text = $"Status: {Sense.CalendarSense.Status}";
        ShowCalendarLink();
        VoiceOn.IsChecked = s.Voice; VoiceReplies.IsChecked = s.VoiceReplies; VoiceWake.IsChecked = s.VoiceWake;
        foreach (ComboBoxItem item in VoiceKeyBox.Items)
            if (string.Equals((string)item.Content, s.VoiceHotkey, StringComparison.OrdinalIgnoreCase)) VoiceKeyBox.SelectedItem = item;
        VoiceStatusText.Text = _voiceStatus?.Invoke() ?? "";
        var natural = Sense.Speech.NaturalVoices();
        var windows = Sense.Speech.Voices();
        string def = natural.Any(v => v.Id == Sense.Speech.NaturalPrefix + Sense.Speech.NaturalDefault)
            ? $"Default ({Sense.Speech.NaturalLabel(Sense.Speech.NaturalDefault)}, natural)"
            : windows.Any(v => v.Name.Contains(Sense.Speech.DefaultName)) ? $"Default ({Sense.Speech.DefaultName})" : "Windows default";
        ReplyVoiceBox.Items.Add(new ComboBoxItem { Content = def, Tag = "" });
        foreach (var v in natural)
            ReplyVoiceBox.Items.Add(new ComboBoxItem { Content = $"{v.Name} — natural ({v.Language})", Tag = v.Id });
        foreach (var v in windows)
            ReplyVoiceBox.Items.Add(new ComboBoxItem { Content = $"{v.Name} — Windows ({v.Language})", Tag = v.Id });
        ReplyVoiceBox.SelectedItem = ReplyVoiceBox.Items.Cast<ComboBoxItem>().FirstOrDefault(i => (string)i.Tag == s.ReplyVoice)
                                     ?? ReplyVoiceBox.Items[0];
        AiOn.IsChecked = s.AiPlanner;
        AiWords.IsChecked = s.AiChoosesWords;
        AiModelBox.SelectedItem = AiModelBox.Items.Cast<ComboBoxItem>().FirstOrDefault(i => (string)i.Tag == s.AiModel) ?? AiModelBox.Items[0];
        ShowAiStatus();
        ShowMemory();
        ShowWatches();
        Tools.Watches.Changed += OnWatchesChanged;
        Closed += (_, _) => Tools.Watches.Changed -= OnWatchesChanged;
        FillPinned();
        Loaded += (_, _) => Dispatcher.BeginInvoke(FillAllApps, System.Windows.Threading.DispatcherPriority.Background);
        // "Add an app…" is a hint: gone when you start typing, back when you leave the box empty
        AddAppBox.GotKeyboardFocus += (_, _) => { if (AddAppBox.Text == "Add an app…") AddAppBox.Text = ""; };
        AddAppBox.LostKeyboardFocus += (_, _) => { if (AddAppBox.Text.Length == 0 && !AddAppBox.IsKeyboardFocusWithin) AddAppBox.Text = "Add an app…"; };
        foreach (ComboBoxItem item in PreviewBox.Items)
            if ((string)item.Tag == s.NotifyPreviews.ToString()) PreviewBox.SelectedItem = item;
        NotifyStatus.Text = $"Status: {Sense.NotifySense.Status}";
        FillApps();
        Sense.NotifySense.HistoryChanged += OnHistory;
        Closed += (_, _) => Sense.NotifySense.HistoryChanged -= OnHistory;
        _loading = false;
        CountEveryToggle();
    }

    /// <summary>
    /// A screen reader, voice access or another program turns a switch without a click: it changes on the screen, but WPF raises no Click, and the
    /// handlers here wait for that one. So a switch that changed and wasn't clicked is taken as clicked. (Found 2027-01-02: nothing was saved.)
    /// </summary>
    void CountEveryToggle()
    {
        System.Windows.Controls.Primitives.ToggleButton? turned = null;
        void Turned(object sender, RoutedEventArgs e)
        {
            if (_loading || e.OriginalSource is not CheckBox box) return;
            turned = box;
            Dispatcher.BeginInvoke(() => { if (turned != box) return; turned = null; box.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent, box)); });
        }
        AddHandler(System.Windows.Controls.Primitives.ToggleButton.CheckedEvent, new RoutedEventHandler(Turned));
        AddHandler(System.Windows.Controls.Primitives.ToggleButton.UncheckedEvent, new RoutedEventHandler(Turned));
        AddHandler(System.Windows.Controls.Primitives.ButtonBase.ClickEvent, new RoutedEventHandler((_, e) => { if (e.OriginalSource == turned) turned = null; }), handledEventsToo: true);
    }

    void OnHistory() => Dispatcher.BeginInvoke(FillApps);

    /// <summary>Every app seen in history or already muted, with a tick when it may notify.</summary>
    void FillApps()
    {
        var muted = _store.Current.MutedApps;
        var apps = Sense.NotifySense.History.Select(h => h.App).Concat(muted).Distinct(StringComparer.OrdinalIgnoreCase).OrderBy(a => a).ToList();
        AppList.Children.Clear();
        foreach (var app in apps)
        {
            var cb = new CheckBox { Content = app, IsChecked = !muted.Contains(app, StringComparer.OrdinalIgnoreCase), Margin = new Thickness(0, 2, 0, 0) };
            cb.Click += (_, _) => _store.Update(s => s.MutedApps = cb.IsChecked == true
                ? s.MutedApps.Where(a => !a.Equals(app, StringComparison.OrdinalIgnoreCase)).ToArray()
                : s.MutedApps.Append(app).ToArray());
            AppList.Children.Add(cb);
        }
        AppListEmpty.Visibility = apps.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    void Notify_Click(object sender, RoutedEventArgs e) => _store.Update(s =>
    {
        s.SenseNotifications = SenseNotifications.IsChecked == true;
        s.DoNotDisturb = Dnd.IsChecked == true;
        s.MessageSound = MessageSound.IsChecked == true;
    });

    void ShowMessageSound()
    {
        string f = _store.Current.MessageSoundFile;
        MessageSoundName.Text = f.Length > 0 ? System.IO.Path.GetFileName(f) : "";
        MessageSoundBack.Visibility = f.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    void MessageSoundTry_Click(object sender, RoutedEventArgs e) => Core.MessageSound.Play(_store.Current.MessageSoundFile);

    void MessageSoundPick_Click(object sender, RoutedEventArgs e)
    {
        var d = new Microsoft.Win32.OpenFileDialog { Title = "A sound for new messages", Filter = "Sounds|*.wav;*.mp3;*.m4a;*.m4r;*.aac;*.wma;*.flac", CheckFileExists = true };
        if (d.ShowDialog(this) != true) return;
        _store.Update(s => s.MessageSoundFile = d.FileName);
        ShowMessageSound();
        Core.MessageSound.Play(d.FileName);
    }

    void MessageSoundBack_Click(object sender, RoutedEventArgs e) { _store.Update(s => s.MessageSoundFile = ""); ShowMessageSound(); Core.MessageSound.Play(); }

    void ShowAiStatus(string? note = null)
    {
        GroqKeyList.Items.Clear();
        for (int i = 0; i < Tools.GroqKeys.All().Count; i++) GroqKeyList.Items.Add(Tools.GroqKeys.Label(i));
        var (count, rejected) = Tools.GroqKeys.Status();
        AiStatusText.Text = note ?? (count == 0
            ? "No key yet: only the quick commands work."
            : $"{count} of {Tools.GroqKeys.Max} keys saved{(rejected > 0 ? $" ({rejected} rejected by Groq)" : "")}; requests take turns across them." +
              (_store.Current.AiPlanner ? "" : " The AI is off."));
    }

    void Ai_Click(object sender, RoutedEventArgs e) { _store.Update(s => s.AiPlanner = AiOn.IsChecked == true); ShowAiStatus(); }

    void AiWords_Click(object sender, RoutedEventArgs e) => _store.Update(s => s.AiChoosesWords = AiWords.IsChecked == true);

    void AiModel_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (_loading || AiModelBox.SelectedItem is not ComboBoxItem { Tag: string m }) return;
        _store.Update(s => s.AiModel = m);
    }

    void ShowCalendarLink(string? note = null)
    {
        bool on = Sense.CalendarLink.On;
        CalendarLinkBox.IsEnabled = !on;
        CalendarLinkButton.Content = on ? "Remove" : "Connect";
        CalendarLinkText.Text = note ?? (on ? $"Connected to {Sense.CalendarLink.Where}, read only. Ask “what's on my calendar today?”"
            : "For Google, Outlook or iCloud: paste your calendar's private iCal link. In Google Calendar: Settings, your calendar's name, “Secret address in iCal format”. " +
              "It is stored encrypted on this PC, and what's in your calendar is never sent to the AI.");
    }

    async void CalendarLink_Click(object sender, RoutedEventArgs e)
    {
        if (Sense.CalendarLink.On) { Sense.CalendarLink.Disconnect(); ShowCalendarLink("Removed from this PC."); return; }
        string address = CalendarLinkBox.Password;
        if (string.IsNullOrWhiteSpace(address)) { ShowCalendarLink("Paste the link first. It starts with https:// and ends with .ics"); return; }
        CalendarLinkButton.IsEnabled = false;
        ShowCalendarLink("Reading your calendar…");
        var (ok, why) = await Sense.CalendarLink.Connect(address);
        CalendarLinkButton.IsEnabled = true;
        if (ok) CalendarLinkBox.Clear();
        ShowCalendarLink(ok ? null : why + ".");
    }

    async void GroqSave_Click(object sender, RoutedEventArgs e)
    {
        string key = GroqKeyBox.Password.Trim();
        if (key.Length == 0) { ShowAiStatus("Paste a key first."); return; }
        ShowAiStatus("Checking the key with Groq…");
        var (ok, why) = await Tools.Planner.CheckKeyAsync(key);
        if (ok) (ok, why) = Tools.GroqKeys.Add(key);
        if (!ok) { ShowAiStatus(why); return; }
        GroqKeyBox.Clear();
        ShowAiStatus($"Key added ({Tools.GroqKeys.All().Count} of {Tools.GroqKeys.Max}). Try “Hey Bolt, what's the weather today?”");
    }

    void GroqRemove_Click(object sender, RoutedEventArgs e)
    {
        if (GroqKeyList.SelectedIndex < 0) { ShowAiStatus("Pick a key in the list first."); return; }
        Tools.GroqKeys.RemoveAt(GroqKeyList.SelectedIndex);
        ShowAiStatus("Key removed.");
    }

    // ---- Bolt Watch: see and stop watches
    void OnWatchesChanged() => Dispatcher.BeginInvoke(() => ShowWatches());

    void ShowWatches(string? note = null)
    {
        var all = Tools.Watches.All();
        WatchList.Items.Clear();
        foreach (var w in all)
            WatchList.Items.Add($"{char.ToUpper(w.Short[0])}{w.Short[1..]}{(w.Repeat ? " · every time" : "")}{(w.Do.Length > 0 ? $" → {w.Do}" : w.FileAction.Length > 0 ? $" → {w.FileAction} it{(w.To.Length > 0 ? $" to {Tools.WatchTools.Folder(w.To)}" : "")}" : " → tell me")}");
        WatchStatusText.Text = note ?? (all.Count == 0 ? "Not watching for anything." : $"{all.Count} of {Tools.Watches.Max} watches.");
    }

    void WatchRemove_Click(object sender, RoutedEventArgs e)
    {
        var all = Tools.Watches.All();
        int i = WatchList.SelectedIndex;
        if (i < 0 || i >= all.Count) { ShowWatches("Pick a watch in the list first."); return; }
        var gone = Tools.Watches.Remove(all[i].Id);
        ShowWatches(gone is null ? "That watch was already gone." : $"Stopped watching for {gone.Short}.");
    }

    void WatchRemoveAll_Click(object sender, RoutedEventArgs e)
    {
        if (Tools.Watches.All().Count == 0) { ShowWatches(); return; }
        int n = Tools.Watches.RemoveAll();
        ShowWatches(n == 1 ? "Stopped 1 watch." : $"Stopped all {n} watches.");
    }

    // ---- Memory (Phase 8): see, add, remove and wipe what Bolt remembers
    readonly List<object> _memoryItems = [];

    void ShowMemory(string? note = null)
    {
        MemoryList.Items.Clear();
        _memoryItems.Clear();
        foreach (var f in Core.Memory.Facts()) { MemoryList.Items.Add(f.Key == Core.Memory.NamesKey ? $"Names to listen for: {f.Value}" : $"My {f.Key} is {f.Value}"); _memoryItems.Add(f); }
        foreach (var c in Core.Memory.Shortcuts()) { MemoryList.Items.Add($"Shortcut: “{c.Phrase}” → {c.Does}"); _memoryItems.Add(c); }
        int facts = Core.Memory.Facts().Count, shortcuts = Core.Memory.Shortcuts().Count;
        MemoryStatusText.Text = note ?? (facts + shortcuts == 0 ? "Bolt doesn't remember anything yet."
            : $"{facts} of {Core.Memory.MaxFacts} facts, {shortcuts} of {Core.Memory.MaxShortcuts} shortcuts.");
    }

    void MemoryAdd_Click(object sender, RoutedEventArgs e)
    {
        string key = MemoryKeyBox.Text.Trim(), value = MemoryValueBox.Text.Trim();
        if (key.Length == 0 || value.Length == 0) { ShowMemory("Fill in both boxes, e.g. My “city” is “Mysuru”."); return; }
        if (Core.Memory.KeyOf(key) is "name of" or Core.Memory.NamesKey)      // "names" is "Sahaj, Priya": added to the ones already there
        {
            var (added, no) = Core.Memory.AddNames(value);
            if (added) { MemoryKeyBox.Clear(); MemoryValueBox.Clear(); }
            ShowMemory(added ? $"Bolt will listen for {value}." : no);
            return;
        }
        var (ok, old, why) = Core.Memory.Remember(key, value);
        if (!ok) { ShowMemory(why == "secret" ? "Bolt never keeps passwords, PINs, card or bank details." : why); return; }
        MemoryKeyBox.Clear(); MemoryValueBox.Clear();
        ShowMemory(old is null ? $"Saved: my {Core.Memory.KeyOf(key)} is {value}." : $"Changed: my {Core.Memory.KeyOf(key)} is {value} (was {old}).");
    }

    void MemoryRemove_Click(object sender, RoutedEventArgs e)
    {
        int i = MemoryList.SelectedIndex;
        if (i < 0 || i >= _memoryItems.Count) { ShowMemory("Pick something in the list first."); return; }
        string done = _memoryItems[i] switch
        {
            Core.Memory.Fact f => Core.Memory.Forget(f.Key) is not null ? $"Forgot your {f.Key}." : "That was already gone.",
            Core.Memory.Shortcut c => Core.Memory.RemoveShortcut(c.Phrase) is not null ? $"Removed the shortcut “{c.Phrase}”." : "That was already gone.",
            _ => "",
        };
        ShowMemory(done);
    }

    void MemoryWipe_Click(object sender, RoutedEventArgs e)
    {
        if (Core.Memory.Facts().Count + Core.Memory.Shortcuts().Count == 0) { Core.Places.Clear(); ShowMemory(); return; }
        var sure = MessageBox.Show(this, "Forget every fact and voice shortcut Bolt has saved? This can't be undone.",
            "Forget everything", MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No);
        if (sure != MessageBoxResult.Yes) return;
        Core.Memory.WipeAll();
        ShowMemory("Bolt has forgotten everything.");
    }

    void Link_Navigate(object sender, System.Windows.Navigation.RequestNavigateEventArgs e)
    {
        System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(e.Uri.AbsoluteUri) { UseShellExecute = true });
        e.Handled = true;
    }

    void Voice_Click(object sender, RoutedEventArgs e)
    {
        _store.Update(s => { s.Voice = VoiceOn.IsChecked == true; s.VoiceReplies = VoiceReplies.IsChecked == true; s.VoiceWake = VoiceWake.IsChecked == true; });
        VoiceStatusText.Text = _voiceStatus?.Invoke() ?? "";
    }

    void ReplyVoice_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (_loading || ReplyVoiceBox.SelectedItem is not ComboBoxItem { Tag: string id }) return;
        _store.Update(s => s.ReplyVoice = id);
    }

    /// <summary>Says a typical reply in the chosen voice, straight from this window (the voice agent isn't needed).</summary>
    async void ReplyVoiceSample_Click(object sender, RoutedEventArgs e)
    {
        const string text = "Playing your song on Spotify. Your timer is set for five minutes.";
        var id = _store.Current.ReplyVoice;
        if (Sense.Speech.Natural(id, Sense.Speech.NaturalVoices().Select(v => v.Id[Sense.Speech.NaturalPrefix.Length..]).ToList()) is not null)
        {
            // Natural voices are made by the voice agent, which may take ~10 s to start the first time.
            if (_sayWith?.Invoke(id, text) == true) return;
            MessageBox.Show(this, "Natural voices are spoken by Bolt Voice. Turn on Bolt Voice above to hear this one.", "Bolt",
                            MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }
        var wav = await Task.Run(() => Sense.Speech.WavAsync(text, id));
        if (wav is null)
        {
            MessageBox.Show(this, "Windows has no text-to-speech voice Bolt can use. Add one in Windows Settings → Time & language → Speech → Add voices. Until then Bolt shows its replies without speaking them.",
                            "Bolt", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }
        try { new System.Media.SoundPlayer(new System.IO.MemoryStream(wav)).Play(); } catch { }
    }

    void VoiceKey_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (VoiceKeyBox.SelectedItem is not ComboBoxItem { Content: string key } || VoiceStatusText is null) return;
        if (key == _store.Current.VoiceHotkey) return;
        _store.Update(s => s.VoiceHotkey = key);
        VoiceStatusText.Text = _voiceStatus?.Invoke() ?? "";
    }

    void Util_Click(object sender, RoutedEventArgs e) => _store.Update(s =>
    {
        s.UtilTimer = UtilTimer.IsChecked == true;
        s.UtilStopwatch = UtilStopwatch.IsChecked == true;
        s.UtilNotes = UtilNotes.IsChecked == true;
        s.UtilClipboard = UtilClipboard.IsChecked == true;
        s.UtilMonitor = UtilMonitor.IsChecked == true;
        s.UtilLauncher = UtilLauncher.IsChecked == true;
        s.UtilShelf = UtilShelf.IsChecked == true;
        s.UtilDownloads = UtilDownloads.IsChecked == true;
        s.UtilScreenshots = UtilScreenshots.IsChecked == true;
        s.UtilCalendar = UtilCalendar.IsChecked == true;
    });

    /// <summary>The pinned apps, each with a Remove link.</summary>
    void FillPinned()
    {
        PinnedList.Children.Clear();
        foreach (var app in _store.Current.PinnedApps)
        {
            var row = new DockPanel { Margin = new Thickness(0, 2, 0, 0), Width = 300, HorizontalAlignment = HorizontalAlignment.Left };
            var remove = new Button { Content = "Remove", Padding = new Thickness(8, 1, 8, 1) };
            DockPanel.SetDock(remove, Dock.Right);
            remove.Click += (_, _) => { _store.Update(s => s.PinnedApps = s.PinnedApps.Where(a => a.Id != app.Id).ToArray()); FillPinned(); };
            row.Children.Add(remove);
            row.Children.Add(new TextBlock { Text = app.Name, VerticalAlignment = VerticalAlignment.Center });
            PinnedList.Children.Add(row);
        }
        if (_store.Current.PinnedApps.Length == 0)
            PinnedList.Children.Add(new TextBlock { Text = "None yet.", Opacity = 0.6 });
        AddAppBox.IsEnabled = _store.Current.PinnedApps.Length < 6;
    }

    void FillAllApps()
    {
        var all = Sense.AppCatalog.All();
        _loading = true;
        AddAppBox.ItemsSource = all;
        AddAppBox.DisplayMemberPath = nameof(Sense.AppEntry.Name);
        AddAppBox.SelectedIndex = -1;
        AddAppBox.Text = "Add an app…";
        _loading = false;
    }

    // Pin on a real choice only: typing in the box auto-selects as you go, so wait for the list to close or Enter.
    void AddApp_Closed(object? sender, EventArgs e) => PinSelected();
    void AddApp_Key(object sender, System.Windows.Input.KeyEventArgs e)
    {
        if (e.Key == System.Windows.Input.Key.Enter) { e.Handled = true; PinSelected(); }
    }

    void PinSelected()
    {
        if (_loading || AddAppBox.SelectedItem is not Sense.AppEntry app) return;
        if (_store.Current.PinnedApps.Length < 6 && _store.Current.PinnedApps.All(a => a.Id != app.Id))
            _store.Update(s => s.PinnedApps = s.PinnedApps.Append(app).ToArray());
        FillPinned();
        Dispatcher.BeginInvoke(() => { _loading = true; AddAppBox.SelectedIndex = -1; AddAppBox.Text = "Add an app…"; _loading = false; });
    }

    void Preview_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (_loading || PreviewBox.SelectedItem is not ComboBoxItem item) return;
        var mode = Enum.Parse<PreviewMode>((string)item.Tag);
        _store.Update(s => s.NotifyPreviews = mode);
    }

    void Placement_Checked(object sender, RoutedEventArgs e)
    {
        if (_loading) return;
        var mode = MacMode.IsChecked == true ? PlacementMode.MacNotch : PlacementMode.Island;
        _store.Update(s => s.Placement = mode);
    }

    void Motion_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (_loading || MotionBox.SelectedItem is not ComboBoxItem item) return;
        var preset = Enum.Parse<MotionPreset>((string)item.Tag);
        _store.Update(s => s.Motion = preset);
    }

    void MakeRoom_Click(object sender, RoutedEventArgs e) => _store.Update(s => s.MakeRoom = MakeRoomBox.IsChecked == true);
    void HideFs_Click(object sender, RoutedEventArgs e) => _store.Update(s => s.HideInFullscreen = HideFs.IsChecked == true);

    void Collapse_Changed(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (CollapseText is not null) CollapseText.Text = $"{e.NewValue:0.0} s";
        if (_loading) return;
        _store.Update(s => s.CollapseDelaySeconds = e.NewValue);
    }

    void Dev_Click(object sender, RoutedEventArgs e) => _openDev();

    void Sense_Click(object sender, RoutedEventArgs e) => _store.Update(s =>
    {
        s.SenseBattery = SenseBattery.IsChecked == true; s.SenseVolume = SenseVolume.IsChecked == true;
        s.SenseBrightness = SenseBrightness.IsChecked == true; s.SenseNetwork = SenseNetwork.IsChecked == true;
        s.SenseBluetooth = SenseBluetooth.IsChecked == true; s.SenseUsb = SenseUsb.IsChecked == true;
        s.SenseMedia = SenseMedia.IsChecked == true;
    });
}
