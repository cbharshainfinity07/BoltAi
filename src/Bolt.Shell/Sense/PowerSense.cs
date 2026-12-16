using Microsoft.Win32;
using System.Runtime.InteropServices;
using Bolt.Shell.Core;
using Serilog;
using Windows.Devices.Power;
using Windows.System.Power;

namespace Bolt.Shell.Sense;

/// <summary>
/// Charger in/out, fully charged, low battery (20% and 10%, once each) and energy saver.
/// Windows.System.Power.PowerManager change events; time estimates from the aggregate battery report.
/// Energy saver comes from the effective power mode notification (powrprof), because Windows 11's newer energy
/// saver can run on the charger and the older EnergySaverStatus API doesn't report it there.
/// </summary>
public sealed class PowerSense : ISenseSource
{
    public string Name => "Battery";
    Action<SenseEvent>? _raise;
    bool _plugged, _fullShown, _hasBattery;
    int _pct;
    readonly HashSet<int> _lowShown = new();
    EnergySaverStatus _saver;
    long _chargingShownAt;
    IntPtr _modeHandle;
    EffectivePowerModeCallback? _modeCallback;   // kept alive for the native side
    int _mode = -1;
    RegistryWatcher? _saverKey;
    int _saverBaseValue;      // EnergySaverState when Bolt started
    bool _saverBaseOn, _saverOn;

    /// <summary>Stopwatch ticks of the last energy saver change (other sources use it to avoid covering the pill).</summary>
    public static long LastSaverChange;

    const uint EFFECTIVE_POWER_MODE_V2 = 2;
    const int EffectivePowerModeBatterySaver = 0;
    delegate void EffectivePowerModeCallback(int mode, IntPtr context);
    [DllImport("powrprof.dll")] static extern int PowerRegisterForEffectivePowerModeNotifications(uint version, EffectivePowerModeCallback cb, IntPtr ctx, out IntPtr handle);
    [DllImport("powrprof.dll")] static extern int PowerUnregisterFromEffectivePowerModeNotifications(IntPtr handle);

    public void Start(Action<SenseEvent> raise)
    {
        _raise = raise;
        _hasBattery = PowerManager.BatteryStatus != BatteryStatus.NotPresent;
        _plugged = PowerManager.PowerSupplyStatus != PowerSupplyStatus.NotPresent;
        _pct = PowerManager.RemainingChargePercent;
        _saver = PowerManager.EnergySaverStatus;
        _fullShown = _pct >= 100;
        PowerManager.PowerSupplyStatusChanged += OnSupply;
        PowerManager.RemainingChargePercentChanged += OnPercent;
        Battery.AggregateBattery.ReportUpdated += OnReport;
        _modeCallback = OnEffectiveMode;
        int hr = PowerRegisterForEffectivePowerModeNotifications(EFFECTIVE_POWER_MODE_V2, _modeCallback, IntPtr.Zero, out _modeHandle);
        if (hr != 0)
        {
            Log.Information("Effective power mode unavailable (0x{Hr:X}); using battery saver status", hr);
            _modeHandle = IntPtr.Zero;
            PowerManager.EnergySaverStatusChanged += OnSaver;
        }
        // Windows 11's energy saver (build 26100+) doesn't always change the effective power mode; it does write
        // HKLM\...\Control\Power\EnergySaverState. The value meaning isn't documented, so the state at startup
        // (from the effective power mode) is the reference: back to that value = that state, any other value = the opposite.
        _saverOn = _mode == EffectivePowerModeBatterySaver || _saver == EnergySaverStatus.On;
        try
        {
            _saverKey = new RegistryWatcher(Registry.LocalMachine, @"SYSTEM\CurrentControlSet\Control\Power", OnSaverKey);
            _saverBaseValue = _saverKey.Read("EnergySaverState") is int v ? v : -1;
            _saverBaseOn = _saverOn;
        }
        catch (Exception ex) { Log.Information("Energy saver registry state not available: {Msg}", ex.Message); }
        Log.Information("Power sense: battery {Has}, plugged {Plugged}, {Pct}%, energy saver {Saver} (state {Value})", _hasBattery, _plugged, _pct, _saverOn, _saverBaseValue);
    }

    void OnSupply(object? s, object e)
    {
        long ts = SenseClock.Now;
        bool plugged = PowerManager.PowerSupplyStatus != PowerSupplyStatus.NotPresent;
        if (plugged == _plugged || !_hasBattery) { _plugged = plugged; return; }
        _plugged = plugged;
        _pct = PowerManager.RemainingChargePercent;
        if (plugged)
        {
            _lowShown.Clear();
            _chargingShownAt = ts;
            Raise(ChargingEvent(ts));
        }
        else
        {
            _fullShown = _pct >= 100;
            Raise(new SenseEvent(Name, IslandContent.Card(IslandStateId.OnBattery, "On battery", DischargeText(), _pct / 100.0, badge: $"{_pct}%"),
                TimeSpan.FromSeconds(2.6), ts, $"Charger removed, {_pct}%"));
        }
    }

    SenseEvent ChargingEvent(long ts) =>
        new(Name, IslandContent.Card(IslandStateId.Charging, "Charging", ChargeText(), _pct / 100.0, badge: $"{_pct}%"),
            TimeSpan.FromSeconds(3), ts, $"Charger connected, {_pct}%");

    void OnPercent(object? s, object e)
    {
        long ts = SenseClock.Now;
        int pct = PowerManager.RemainingChargePercent;
        int before = _pct; _pct = pct;
        if (!_hasBattery) return;
        if (_plugged && pct >= 100 && !_fullShown)
        {
            _fullShown = true;
            Raise(new SenseEvent(Name, IslandContent.Card(IslandStateId.FullyCharged, "Fully charged", "You can unplug the charger", 1, badge: "100%"),
                TimeSpan.FromSeconds(3), ts, "Fully charged"));
            return;
        }
        if (_plugged) return;
        foreach (int level in new[] { 10, 20 })
        {
            if (pct <= level && before > level && _lowShown.Add(level))
            {
                Raise(new SenseEvent(Name, IslandContent.Card(IslandStateId.LowBattery, "Low battery", DischargeText("Plug in soon"), pct / 100.0, badge: $"{pct}%"),
                    TimeSpan.FromSeconds(4), ts, $"Low battery, {pct}%"));
                break;
            }
        }
    }

    void OnSaver(object? s, object e)
    {
        long ts = SenseClock.Now;
        var now = PowerManager.EnergySaverStatus;
        var before = _saver;
        if (now == before) return;
        _saver = now;
        // Windows reports Disabled on the charger and Off on battery, so plugging/unplugging flips between those.
        // Only a real switch involving On is worth showing.
        if (now != EnergySaverStatus.On && before != EnergySaverStatus.On) return;
        bool on = now == EnergySaverStatus.On;
        Raise(new SenseEvent(Name, IslandContent.Compact(IslandStateId.BatterySaver, on ? "On" : "Off", flag: on),
            TimeSpan.FromSeconds(2.2), ts, $"Energy saver {(on ? "on" : "off")}"));
    }

    /// <summary>Called once right after registering (current mode), then on every change.</summary>
    void OnEffectiveMode(int mode, IntPtr ctx)
    {
        long ts = SenseClock.Now;
        int before = _mode;
        _mode = mode;
        if (before == -1) { Log.Information("Effective power mode {Mode}", mode); return; }
        bool wasSaver = before == EffectivePowerModeBatterySaver, isSaver = mode == EffectivePowerModeBatterySaver;
        if (wasSaver == isSaver) return;
        SaverChanged(isSaver, ts, "power mode");
    }

    void OnSaverKey()
    {
        long ts = SenseClock.Now;
        if (_saverKey?.Read("EnergySaverState") is not int v || _saverBaseValue < 0) return;
        bool on = v == _saverBaseValue ? _saverBaseOn : !_saverBaseOn;
        SaverChanged(on, ts, $"registry {v}");
    }

    /// <summary>Both sources may report the same toggle; only the first one shows.</summary>
    void SaverChanged(bool on, long ts, string via)
    {
        lock (this)
        {
            if (on == _saverOn) return;
            _saverOn = on;
        }
        LastSaverChange = ts;
        Log.Information("Energy saver {On} via {Via}", on, via);
        Raise(new SenseEvent(Name, IslandContent.Compact(IslandStateId.BatterySaver, on ? "On" : "Off", flag: on),
            TimeSpan.FromSeconds(2.2), ts, $"Energy saver {(on ? "on" : "off")}"));
    }

    /// <summary>Windows often learns the charge rate a few seconds after plug-in: update the card in place if it is still up.</summary>
    void OnReport(Battery sender, object e)
    {
        if (!_plugged || _chargingShownAt == 0) return;
        double since = (SenseClock.Now - _chargingShownAt) / (double)System.Diagnostics.Stopwatch.Frequency;
        if (since > 2.5) { _chargingShownAt = 0; return; }
        string text = ChargeText();
        if (text != "Plugged in") { _chargingShownAt = 0; Raise(ChargingEvent(SenseClock.Now) with { Duration = TimeSpan.FromSeconds(3 - since) }); }
    }

    static string ChargeText()
    {
        try
        {
            var r = Battery.AggregateBattery.GetReport();
            if (r.ChargeRateInMilliwatts is int rate && rate > 0 &&
                r.FullChargeCapacityInMilliwattHours is int full && r.RemainingCapacityInMilliwattHours is int rem && full > rem)
                return Format(TimeSpan.FromHours((full - rem) / (double)rate)) + " until full";
        }
        catch (Exception ex) { Log.Debug(ex, "Battery report unavailable"); }
        return "Plugged in";
    }

    static string DischargeText(string fallback = "Running on battery power")
    {
        var t = PowerManager.RemainingDischargeTime;
        return t > TimeSpan.FromMinutes(1) && t < TimeSpan.FromHours(48) ? "About " + Format(t) + " left" : fallback;
    }

    static string Format(TimeSpan t) =>
        t.TotalHours >= 1 ? $"{(int)t.TotalHours} h {t.Minutes} min" : $"{Math.Max(1, t.Minutes)} min";

    void Raise(SenseEvent e) => _raise?.Invoke(e);

    public void Dispose()
    {
        PowerManager.PowerSupplyStatusChanged -= OnSupply;
        PowerManager.RemainingChargePercentChanged -= OnPercent;
        PowerManager.EnergySaverStatusChanged -= OnSaver;
        Battery.AggregateBattery.ReportUpdated -= OnReport;
        _saverKey?.Dispose();
        if (_modeHandle != IntPtr.Zero) { PowerUnregisterFromEffectivePowerModeNotifications(_modeHandle); _modeHandle = IntPtr.Zero; }
    }
}
