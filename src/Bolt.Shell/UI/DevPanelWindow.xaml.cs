using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using Bolt.Shell.Core;
using Bolt.Shell.Island;

namespace Bolt.Shell.UI;

public partial class DevPanelWindow : Window
{
    readonly IslandWindow _island;
    readonly SettingsStore _store;
    readonly DispatcherTimer _cycle = new() { Interval = TimeSpan.FromSeconds(1.8) };
    bool _loading = true;
    int _cycleIndex;

    static readonly (IslandStateId id, string label)[] States =
    [
        (IslandStateId.Idle, "Idle"),
        (IslandStateId.Clock, "Clock (real)"),
        (IslandStateId.PreviewCompact, "Compact"),
        (IslandStateId.PreviewSplit, "Two activities"),
        (IslandStateId.PreviewExpanded84, "Expanded 84"),
        (IslandStateId.PreviewExpanded124, "Expanded 124"),
        (IslandStateId.PreviewExpanded160, "Expanded 160"),
    ];

    public DevPanelWindow(IslandWindow island, SettingsStore store)
    {
        InitializeComponent();
        _island = island;
        _store = store;

        foreach (var (id, label) in States)
        {
            var b = new Button { Content = label, Margin = new Thickness(0, 0, 6, 6), Tag = id };
            b.Click += (_, _) => { StopCycle(); _island.Show(id); };
            StateButtons.Children.Add(b);
        }
        MacMode.IsChecked = store.Current.Placement == PlacementMode.MacNotch;
        IslandMode.IsChecked = store.Current.Placement == PlacementMode.Island;
        SetLab(_island.MotionOverride ?? MotionParams.For(store.Current.Motion));
        Slow.IsChecked = _island.SlowMotion;

        _island.FrameStatsMeasured += OnStats;
        _island.EventShown += OnEvent;
        _cycle.Tick += (_, _) => { _cycleIndex = (_cycleIndex + 1) % States.Length; _island.Show(States[_cycleIndex].id); };
        Closed += (_, _) => { _island.FrameStatsMeasured -= OnStats; _island.EventShown -= OnEvent; StopCycle(); };
        _loading = false;
    }

    void OnEvent(string label, double ms)
    {
        Events.Items.Insert(0, $"{DateTime.Now:HH:mm:ss}  {ms,6:0.0} ms  {label}");
        while (Events.Items.Count > 50) Events.Items.RemoveAt(Events.Items.Count - 1);
    }

    void OnStats(FrameStats s)
    {
        if (s.Frames == 0) return;
        double budget = s.RefreshHz > 0 ? 1000 / s.RefreshHz : 0;
        Stats.Text =
            $"Display refresh    {s.RefreshHz:0.#} Hz ({budget:0.00} ms per frame)\n" +
            $"Animation length   {s.DurationMs:0} ms, {s.Frames} frames\n" +
            $"Frame interval     avg {s.AvgIntervalMs:0.00} ms · p95 {s.P95IntervalMs:0.00} ms · max {s.MaxIntervalMs:0.00} ms";
    }

    void SetLab(MotionParams m)
    {
        _loading = true;
        Resp.Value = m.Response; Damp.Value = m.Damping; Str.Value = m.Stretch;
        UpdateLabels();
        _loading = false;
    }

    void UpdateLabels()
    {
        RespT.Text = $"{Resp.Value:0.00} s";
        DampT.Text = $"{Damp.Value:0.00}";
        StrT.Text = $"{Str.Value * 100:0}%";
    }

    void Preset_Click(object sender, RoutedEventArgs e)
    {
        var p = Enum.Parse<MotionPreset>((string)((Button)sender).Tag);
        _island.MotionOverride = null;
        _store.Update(s => s.Motion = p);
        SetLab(MotionParams.For(p));
    }

    void Lab_Changed(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (RespT is null || DampT is null || StrT is null) return;
        UpdateLabels();
        if (_loading) return;
        _island.MotionOverride = new MotionParams(Resp.Value, Damp.Value, Str.Value);
        _island.Refresh();
    }

    void Mode_Checked(object sender, RoutedEventArgs e)
    {
        if (_loading) return;
        _store.Update(s => s.Placement = MacMode.IsChecked == true ? PlacementMode.MacNotch : PlacementMode.Island);
    }

    void Slow_Click(object sender, RoutedEventArgs e) { _island.SlowMotion = Slow.IsChecked == true; _island.Refresh(); }

    void Cycle_Click(object sender, RoutedEventArgs e)
    {
        if (_cycle.IsEnabled) { StopCycle(); return; }
        _cycleIndex = Array.FindIndex(States, s => s.id == _island.State);
        _cycle.Start();
        CycleBtn.Content = "Stop cycling";
    }

    void StopCycle() { _cycle.Stop(); CycleBtn.Content = "Cycle through all states"; }
}
