using Microsoft.Win32;
using Bolt.Shell.Core;
using Serilog;
using Windows.Devices.Radios;

namespace Bolt.Shell.Sense;

/// <summary>
/// Wi-Fi or Bluetooth switched on/off (Windows.Devices.Radios StateChanged).
/// When airplane mode flips, Windows turns the radios off/on too; those are left to the airplane pill.
/// </summary>
public sealed class RadioSense(RadioKind kind) : ISenseSource
{
    public string Name => kind == RadioKind.WiFi ? "Wi-Fi radio" : "Bluetooth radio";

    /// <summary>Stopwatch ticks when the Wi-Fi radio last went off (the network source then skips its "Offline" card).</summary>
    public static long LastWifiOff;

    Action<SenseEvent>? _raise;
    readonly List<Radio> _radios = new();
    readonly Dictionary<Radio, RadioState> _state = new();
    bool _airplane;

    public void Start(Action<SenseEvent> raise)
    {
        _raise = raise;
        _airplane = Airplane();
        _ = StartAsync();
    }

    async Task StartAsync()
    {
        try
        {
            foreach (var r in await Radio.GetRadiosAsync())
            {
                if (r.Kind != kind) continue;
                _radios.Add(r);
                lock (_state) _state[r] = r.State;
                r.StateChanged += OnChanged;
            }
            Log.Information("{Name} sense: {Count} radio(s), {State}", Name, _radios.Count, string.Join(",", _radios.Select(r => r.State)));
        }
        catch (Exception ex) { Log.Warning(ex, "{Name} radios unavailable", Name); }
    }

    void OnChanged(Radio r, object args)
    {
        long ts = SenseClock.Now;
        var now = r.State;
        lock (_state)
        {
            if (_state.TryGetValue(r, out var before) && before == now) return;
            _state[r] = now;
        }
        if (now is not (RadioState.On or RadioState.Off)) return;
        bool on = now == RadioState.On;
        if (kind == RadioKind.WiFi && !on) LastWifiOff = ts;
        _ = RaiseLater(on, ts);
    }

    /// <summary>Wait briefly: if airplane mode is what flipped the radio, stay quiet (airplane mode shows its own pill).</summary>
    async Task RaiseLater(bool on, long ts)
    {
        await Task.Delay(250);
        bool airplane = Airplane();
        bool airplaneFlipped = airplane != _airplane;
        _airplane = airplane;
        if (airplaneFlipped || (airplane && !on)) return;
        var id = kind == RadioKind.WiFi ? IslandStateId.WifiRadio : IslandStateId.BluetoothRadio;
        _raise?.Invoke(new SenseEvent(Name, IslandContent.Compact(id, on ? "On" : "Off", flag: on),
            TimeSpan.FromSeconds(2.2), ts, $"{(kind == RadioKind.WiFi ? "Wi-Fi" : "Bluetooth")} {(on ? "on" : "off")}"));
    }

    static bool Airplane() =>
        Registry.GetValue(@"HKEY_LOCAL_MACHINE\SYSTEM\CurrentControlSet\Control\RadioManagement\SystemRadioState", "", 0) is int v && v == 1;

    public void Dispose()
    {
        foreach (var r in _radios) r.StateChanged -= OnChanged;
        _radios.Clear();
    }
}
