using System.Net.NetworkInformation;
using System.Text.RegularExpressions;
using Microsoft.Win32;
using Bolt.Shell.Core;
using Serilog;
using Windows.Networking.Connectivity;
using Windows.Networking.NetworkOperators;
using WinNet = Windows.Networking.Connectivity.NetworkInformation;

namespace Bolt.Shell.Sense;

/// <summary>
/// Wi-Fi / Ethernet / offline (NetworkStatusChanged), VPN (address-change events + adapter check) and
/// airplane mode (registry change notification). Bursts of network events are coalesced.
/// </summary>
public sealed partial class NetworkSense : ISenseSource
{
    public string Name => "Network";
    Action<SenseEvent>? _raise;
    Debouncer? _netDebounce;
    RegistryWatcher? _radio;
    long _firstEventTs;
    (string kind, string name) _last;
    bool _vpnOn, _airplane, _hotspot;
    string _vpnName = "";

    [GeneratedRegex(@"vpn|wireguard|wintun|tap-windows|openvpn|surfshark|cloudflare|warp|nord|proton|expressvpn|urban|fortinet|anyconnect|globalprotect|zerotier|tailscale", RegexOptions.IgnoreCase)]
    private static partial Regex VpnPattern();

    public void Start(Action<SenseEvent> raise)
    {
        _raise = raise;
        _last = Snapshot();
        (_vpnOn, _vpnName) = Vpn();
        _hotspot = Hotspot() == true;
        _netDebounce = new Debouncer(TimeSpan.FromMilliseconds(350), Evaluate);
        WinNet.NetworkStatusChanged += OnStatus;
        NetworkChange.NetworkAddressChanged += OnAddress;
        try
        {
            _radio = new RegistryWatcher(Registry.LocalMachine, @"SYSTEM\CurrentControlSet\Control\RadioManagement\SystemRadioState", OnRadio);
            _airplane = Airplane();
        }
        catch (Exception ex) { Log.Information("Airplane mode state not available: {Msg}", ex.Message); }
        Log.Information("Network sense: {Kind} {Name}, VPN {Vpn}, airplane {Air}", _last.kind, _last.name, _vpnOn, _airplane);
    }

    void OnStatus(object? sender) { Stamp(); _netDebounce?.Kick(); }
    void OnAddress(object? sender, EventArgs e) { Stamp(); _netDebounce?.Kick(); }
    void Stamp() { if (_firstEventTs == 0) _firstEventTs = SenseClock.Now; }

    void Evaluate()
    {
        long ts = _firstEventTs != 0 ? _firstEventTs : SenseClock.Now;
        _firstEventTs = 0;

        var vpn = Vpn();
        if (vpn.on != _vpnOn)
        {
            _vpnOn = vpn.on; _vpnName = vpn.name;
            _raise?.Invoke(new SenseEvent(Name, IslandContent.Compact(IslandStateId.Vpn, vpn.on ? "On" : "Off", flag: vpn.on),
                TimeSpan.FromSeconds(2.2), ts, $"VPN {(vpn.on ? "on" : "off")}{(vpn.on ? $" ({vpn.name})" : "")}"));
            return;   // a VPN toggle also reshuffles adapters; don't double-report it as a network change
        }

        // mobile hotspot: turning it on/off brings its virtual adapter up/down, which fires the address-change event
        if (Hotspot() is bool hs && hs != _hotspot)
        {
            _hotspot = hs;
            _raise?.Invoke(new SenseEvent(Name, IslandContent.Compact(IslandStateId.Hotspot, hs ? "On" : "Off", flag: hs),
                TimeSpan.FromSeconds(2.2), ts, $"Mobile hotspot {(hs ? "on" : "off")}"));
            return;
        }

        var now = Snapshot();
        if (now == _last) return;
        _last = now;
        if (_airplane && now.kind == "offline") return;   // airplane mode already said it
        if (now.kind == "offline" && ts - RadioSense.LastWifiOff < System.Diagnostics.Stopwatch.Frequency * 5) return;   // "Wi-Fi Off" already said it
        var (content, label) = now.kind switch
        {
            "wifi" => (IslandContent.Card(IslandStateId.WifiConnected, now.name.Length > 0 ? now.name : "Wi-Fi", WifiSubtitle(), WifiBars()), $"Wi-Fi joined {now.name}"),
            "ethernet" => (IslandContent.Card(IslandStateId.EthernetConnected, "Ethernet", HasInternet() ? "Connected" : "Connected · No internet"), "Ethernet connected"),
            "other" => (IslandContent.Card(IslandStateId.EthernetConnected, now.name, "Connected"), $"Connected via {now.name}"),
            _ => (IslandContent.Card(IslandStateId.Offline, "Offline", "No network connection"), "Offline"),
        };
        _raise?.Invoke(new SenseEvent(Name, content, TimeSpan.FromSeconds(2.6), ts, label));
    }

    void OnRadio()
    {
        long ts = SenseClock.Now;
        bool on = Airplane();
        if (on == _airplane) return;
        _airplane = on;
        _raise?.Invoke(new SenseEvent(Name, IslandContent.Compact(IslandStateId.Airplane, on ? "On" : "Off", flag: on),
            TimeSpan.FromSeconds(2.2), ts, $"Airplane mode {(on ? "on" : "off")}"));
    }

    bool Airplane() => _radio?.Read("") is int v && v == 1;

    /// <summary>"You're on the Wi-Fi Home, and the internet works."</summary>
    internal static string Said()
    {
        var (kind, name) = Snapshot();
        bool web = WinNet.GetInternetConnectionProfile()?.GetNetworkConnectivityLevel() == NetworkConnectivityLevel.InternetAccess;
        string on = kind switch { "wifi" => name.Length > 0 ? $"You're on the Wi-Fi {name}" : "You're on Wi-Fi", "ethernet" => "You're connected by cable", "other" => "You're on mobile data", _ => "" };
        return on.Length == 0 ? "You're offline right now" : on + (web ? ", and the internet works" : ", but there's no internet on it");
    }

    /// <summary>The physical connection in use (VPN adapters are skipped so a VPN doesn't look like a new network).</summary>
    internal static (string kind, string name) Snapshot()
    {
        try
        {
            var candidates = new List<ConnectionProfile>();
            if (WinNet.GetInternetConnectionProfile() is { } inet) candidates.Add(inet);
            candidates.AddRange(WinNet.GetConnectionProfiles().Where(p => p.GetNetworkConnectivityLevel() != NetworkConnectivityLevel.None));
            foreach (var p in candidates)
            {
                uint iana = p.NetworkAdapter?.IanaInterfaceType ?? 0;
                if (iana is 23 or 53 or 131) continue;   // PPP, virtual, tunnel
                if (p.IsWlanConnectionProfile) return ("wifi", p.WlanConnectionProfileDetails.GetConnectedSsid() ?? "");
                if (iana == 6) return ("ethernet", "Ethernet");
                if (p.IsWwanConnectionProfile) return ("other", "Mobile data");
            }
        }
        catch (Exception ex) { Log.Debug(ex, "Network snapshot failed"); }
        return ("offline", "");
    }

    static double WifiBars()
    {
        try
        {
            var p = WinNet.GetConnectionProfiles().FirstOrDefault(x => x.IsWlanConnectionProfile && x.GetNetworkConnectivityLevel() != NetworkConnectivityLevel.None);
            if (p?.GetSignalBars() is byte bars) return bars / 5.0;
        }
        catch { }
        return 1;
    }

    /// <summary>Mobile hotspot state of the internet connection, or null if this PC can't share it.</summary>
    static bool? Hotspot()
    {
        try
        {
            if (WinNet.GetInternetConnectionProfile() is not { } p) return false;
            var m = NetworkOperatorTetheringManager.CreateFromConnectionProfile(p);
            return m.TetheringOperationalState == TetheringOperationalState.On;
        }
        catch { return null; }
    }

    static bool HasInternet() => WinNet.GetInternetConnectionProfile()?.GetNetworkConnectivityLevel() == NetworkConnectivityLevel.InternetAccess;
    static string WifiSubtitle() => HasInternet() ? "Connected" : "Connected · No internet";

    static (bool on, string name) Vpn()
    {
        foreach (var n in NetworkInterface.GetAllNetworkInterfaces())
        {
            if (n.OperationalStatus != OperationalStatus.Up) continue;
            if (n.NetworkInterfaceType == NetworkInterfaceType.Loopback) continue;
            bool typed = n.NetworkInterfaceType is NetworkInterfaceType.Ppp;
            bool named = VpnPattern().IsMatch(n.Description) || VpnPattern().IsMatch(n.Name);
            if (typed || named) return (true, n.Name);
        }
        return (false, "");
    }

    public void Dispose()
    {
        WinNet.NetworkStatusChanged -= OnStatus;
        NetworkChange.NetworkAddressChanged -= OnAddress;
        _netDebounce?.Dispose();
        _radio?.Dispose();
    }
}
