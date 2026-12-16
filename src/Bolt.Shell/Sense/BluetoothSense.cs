using System.Collections.Concurrent;
using System.Text.RegularExpressions;
using Bolt.Shell.Core;
using Serilog;
using Windows.Devices.Bluetooth;
using Windows.Devices.Enumeration;

namespace Bolt.Shell.Sense;

/// <summary>
/// Paired Bluetooth devices connecting / disconnecting (DeviceWatcher on association endpoints, classic and LE).
/// Battery comes from the Windows Bluetooth battery property when the device reports one — usually a single value;
/// separate left/right/case levels are not exposed generically.
/// </summary>
public sealed partial class BluetoothSense : ISenseSource
{
    public string Name => "Bluetooth";
    const string IsConnected = "System.Devices.Aep.IsConnected", ContainerId = "System.Devices.Aep.ContainerId",
        Major = "System.Devices.Aep.Bluetooth.Cod.Major", BatteryKey = "{104EA319-6EE2-4701-BD47-8DDBF425BBE5} 2";

    sealed class Dev { public string Name = ""; public bool Connected; public Guid Container; public int Major = -1; }

    Action<SenseEvent>? _raise;
    readonly List<DeviceWatcher> _watchers = new();
    readonly ConcurrentDictionary<string, Dev> _devs = new();
    readonly ConcurrentDictionary<Guid, (bool connected, long ts)> _recent = new();
    int _enumerated;

    [GeneratedRegex(@"bud|pod|head|ear|airdopes|\bwh-|\bwf-|beats|jabra|buds|tws|neckband", RegexOptions.IgnoreCase)]
    private static partial Regex AudioName();

    public void Start(Action<SenseEvent> raise)
    {
        _raise = raise;
        string[] props = [IsConnected, ContainerId, Major];
        foreach (var selector in new[] { BluetoothDevice.GetDeviceSelectorFromPairingState(true), BluetoothLEDevice.GetDeviceSelectorFromPairingState(true) })
        {
            var w = DeviceInformation.CreateWatcher(selector, props, DeviceInformationKind.AssociationEndpoint);
            w.Added += OnAdded;
            w.Updated += OnUpdated;
            w.Removed += (sender, u) => _devs.TryRemove(u.Id, out var removed);
            w.EnumerationCompleted += (_, _) => Interlocked.Increment(ref _enumerated);
            w.Start();
            _watchers.Add(w);
        }
    }

    bool Ready => Volatile.Read(ref _enumerated) >= _watchers.Count;

    void OnAdded(DeviceWatcher w, DeviceInformation info)
    {
        var d = new Dev { Name = info.Name };
        Apply(d, info.Properties);
        _devs[info.Id] = d;
    }

    void OnUpdated(DeviceWatcher w, DeviceInformationUpdate u)
    {
        long ts = SenseClock.Now;
        if (!_devs.TryGetValue(u.Id, out var d)) return;
        bool was = d.Connected;
        Apply(d, u.Properties);
        if (!Ready || was == d.Connected || !u.Properties.ContainsKey(IsConnected)) return;

        // dual-mode devices appear on both watchers: report each container's change once
        if (d.Container != Guid.Empty && _recent.TryGetValue(d.Container, out var r) && r.connected == d.Connected &&
            (ts - r.ts) < System.Diagnostics.Stopwatch.Frequency * 3) return;
        if (d.Container != Guid.Empty) _recent[d.Container] = (d.Connected, ts);

        int variant = d.Major == 4 || AudioName().IsMatch(d.Name) ? 1 : 0;
        var id = d.Connected ? IslandStateId.BluetoothConnected : IslandStateId.BluetoothDisconnected;
        var content = IslandContent.Card(id, d.Name, d.Connected ? "Connected" : "Disconnected", variant: variant);
        _raise?.Invoke(new SenseEvent(Name, content, TimeSpan.FromSeconds(3), ts, $"{d.Name} {(d.Connected ? "connected" : "disconnected")}"));
        if (d.Connected && d.Container != Guid.Empty) _ = AddBatteryAsync(d, content);
    }

    /// <summary>Windows fills in the battery level shortly after connecting: look twice, then update the card in place.</summary>
    async Task AddBatteryAsync(Dev d, IslandContent content)
    {
        foreach (int delay in new[] { 400, 2000 })
        {
            await Task.Delay(delay);
            if (!d.Connected) return;
            try
            {
                var found = await DeviceInformation.FindAllAsync($"System.Devices.ContainerId:=\"{{{d.Container}}}\"", [BatteryKey], DeviceInformationKind.Device);
                var level = found.Select(f => f.Properties.TryGetValue(BatteryKey, out var v) ? v : null).OfType<byte>().Cast<byte?>().FirstOrDefault();
                if (level is byte b)
                {
                    _raise?.Invoke(new SenseEvent(Name, content with { Badge = $"{b}%", Value = b / 100.0 }, TimeSpan.FromSeconds(2.5),
                        SenseClock.Now, $"{d.Name} battery {b}%"));
                    return;
                }
            }
            catch (Exception ex) { Log.Debug(ex, "Bluetooth battery lookup failed"); }
        }
    }

    static void Apply(Dev d, IReadOnlyDictionary<string, object> p)
    {
        if (p.TryGetValue(IsConnected, out var c) && c is bool b) d.Connected = b;
        if (p.TryGetValue(ContainerId, out var g) && g is Guid guid) d.Container = guid;
        if (p.TryGetValue(Major, out var m) && m is byte mj) d.Major = mj;
        else if (m is uint mu) d.Major = (int)mu;
    }

    public void Dispose()
    {
        foreach (var w in _watchers)
            if (w.Status is DeviceWatcherStatus.Started or DeviceWatcherStatus.EnumerationCompleted) w.Stop();
        _watchers.Clear();
    }
}
