using System.Management;
using Microsoft.Win32;
using Bolt.Shell.Core;
using Serilog;

namespace Bolt.Shell.Sense;

/// <summary>
/// Built-in screen brightness (WMI WmiMonitorBrightnessEvent) and Night light (registry change notification).
/// External monitors over DDC/CI have no change events, so they are not covered (that would need polling).
/// </summary>
public sealed class DisplaySense : ISenseSource
{
    public string Name => "Brightness";
    const string StoreKey = @"Software\Microsoft\Windows\CurrentVersion\CloudStore\Store\DefaultAccount\Current";
    const string NightKey = StoreKey + @"\default$windows.data.bluelightreduction.bluelightreductionstate\windows.data.bluelightreduction.bluelightreductionstate";

    Action<SenseEvent>? _raise;
    ManagementEventWatcher? _wmi;
    RegistryWatcher? _store;
    WnfWatcher? _wnf;
    System.Threading.Timer? _recheck;

    // WNF state names that changed on every Night light toggle (found by diffing all registered names while toggling).
    // They carry no on/off value themselves, so they only trigger a re-read of the Night light registry blob.
    static readonly ulong[] NightWnf = [0x0D83063EA3BF5035, 0x418A073AA3BC9835, 0x41960A2EA3BC6875];
    string[] _nightPaths = [];
    readonly Dictionary<string, string> _nightRaw = new();
    bool _nightOn;
    int _lastBrightness = -1;

    public void Start(Action<SenseEvent> raise)
    {
        _raise = raise;
        try
        {
            // Windows replaces the Night light keys on each toggle (a watch on the key itself goes stale), so the
            // CloudStore parent is watched with its subtree and both state keys are re-opened on every change.
            _nightPaths = PerDeviceKey() is { } per ? [NightKey, per] : [NightKey];
            foreach (var p in _nightPaths) _nightRaw[p] = Hex(p);
            _nightOn = ReadNight(NightKey);
            _store = new RegistryWatcher(Registry.CurrentUser, StoreKey, OnStoreChanged);
            _recheck = new System.Threading.Timer(_ => OnStoreChanged());
            _wnf = new WnfWatcher(NightWnf, () => { OnStoreChanged(); _recheck.Change(250, Timeout.Infinite); });
            Log.Information("Night light watch: {Count} WNF subscription(s)", _wnf.Count);
        }
        catch (Exception ex) { Log.Information("Night light state not available: {Msg}", ex.Message); }

        try
        {
            _wmi = new ManagementEventWatcher(new ManagementScope(@"root\WMI"), new EventQuery("SELECT * FROM WmiMonitorBrightnessEvent"));
            _wmi.EventArrived += OnBrightness;
            _wmi.Start();
            Log.Information("Brightness sense started (Night light {On})", _nightOn);
        }
        catch (Exception ex) { Log.Information("No built-in screen brightness events: {Msg}", ex.Message); }
    }

    void OnBrightness(object sender, EventArrivedEventArgs e)
    {
        long ts = SenseClock.Now;
        int b = Convert.ToInt32(e.NewEvent["Brightness"]);
        if (b == _lastBrightness) return;
        _lastBrightness = b;
        // energy saver dims the screen itself; that dimming shouldn't replace the energy saver pill
        if (ts - PowerSense.LastSaverChange < System.Diagnostics.Stopwatch.Frequency * 2) return;
        var content = IslandContent.Card(IslandStateId.Brightness, "Brightness", _nightOn ? "Night light" : "", b / 100.0, _nightOn, badge: b.ToString());
        _raise?.Invoke(new SenseEvent(Name, content, TimeSpan.FromSeconds(1.5), ts, $"Brightness {b}%"));
    }

    /// <summary>Any CloudStore write or WNF trigger lands here; only a changed Night light blob counts.</summary>
    void OnStoreChanged()
    {
        lock (_nightRaw) OnStoreChangedLocked();
    }

    void OnStoreChangedLocked()
    {
        long ts = SenseClock.Now;
        foreach (var path in _nightPaths)
        {
            string hex = Hex(path);
            lock (_nightRaw)
            {
                if (_nightRaw.TryGetValue(path, out var before) && before == hex) continue;
                _nightRaw[path] = hex;
            }
            if (hex.Length == 0) continue;   // key mid-rewrite; the next notification carries the new value
            bool on = ReadNight(path);
            Log.Information("Night light data changed ({Key}, reads {On}): {Hex}", path == NightKey ? "default" : "per-device", on, hex);
            if (on == _nightOn) continue;
            _nightOn = on;
            _raise?.Invoke(new SenseEvent(Name, IslandContent.Compact(IslandStateId.NightLight, on ? "On" : "Off", flag: on),
                TimeSpan.FromSeconds(2.2), ts, $"Night light {(on ? "on" : "off")}"));
        }
    }

    static string? PerDeviceKey()
    {
        using var store = Registry.CurrentUser.OpenSubKey(StoreKey);
        var per = store?.GetSubKeyNames().FirstOrDefault(n => n.EndsWith("$windows.data.bluelightreduction.bluelightreductionstateperdevice", StringComparison.OrdinalIgnoreCase));
        return per != null ? $@"{StoreKey}\{per}\windows.data.bluelightreduction.bluelightreductionstateperdevice" : null;
    }

    static byte[]? Data(string path)
    {
        try { using var k = Registry.CurrentUser.OpenSubKey(path); return k?.GetValue("Data") as byte[]; }
        catch { return null; }
    }

    static string Hex(string path) => Data(path) is { } d ? Convert.ToHexString(d) : "";

    /// <summary>
    /// The Night light state blob isn't documented. Observed format: a header (43 42 01 00), a timestamp, then a
    /// second 43 42 01 00 record; when Night light is on that record starts with 10 00 before the D0 0A field.
    /// If the format is unrecognised we report "off" rather than guess.
    /// </summary>
    static bool ReadNight(string path)
    {
        if (Data(path) is not { } d) return false;
        for (int i = 4; i + 5 < d.Length; i++)
            if (d[i] == 0x43 && d[i + 1] == 0x42 && d[i + 2] == 0x01 && d[i + 3] == 0x00)
                return d[i + 4] == 0x10 && d[i + 5] == 0x00;
        return false;
    }

    public void Dispose()
    {
        if (_wmi is not null) { try { _wmi.Stop(); } catch { } _wmi.Dispose(); }
        _store?.Dispose();
        _wnf?.Dispose();
        _recheck?.Dispose();
    }
}
