using System.Windows.Threading;
using Bolt.Shell.Core;
using Serilog;

namespace Bolt.Shell.Sense;

/// <summary>
/// Owns the event sources. A source that is switched off in Settings is disposed, so it costs nothing.
/// Events are marshalled to the UI thread and handed to the island.
/// </summary>
public sealed class SenseHub : IDisposable
{
    readonly SettingsStore _settings;
    readonly Dispatcher _ui;
    readonly Action<SenseEvent> _show;
    readonly Dictionary<string, ISenseSource> _running = new();

    public UsbSense? Usb => _running.TryGetValue("USB", out var s) ? (UsbSense)s : null;

    public SenseHub(SettingsStore settings, Dispatcher ui, Action<SenseEvent> show)
    {
        _settings = settings;
        _ui = ui;
        _show = show;
        settings.Changed += _ => Apply();
        Apply();
    }

    void Apply()
    {
        var s = _settings.Current;
        Toggle("Battery", s.SenseBattery, () => new PowerSense());
        Toggle("Volume", s.SenseVolume, () => new AudioSense());
        Toggle("Brightness", s.SenseBrightness, () => new DisplaySense());
        Toggle("Network", s.SenseNetwork, () => new NetworkSense());
        Toggle("Wi-Fi radio", s.SenseNetwork, () => new RadioSense(Windows.Devices.Radios.RadioKind.WiFi));
        Toggle("Bluetooth", s.SenseBluetooth, () => new BluetoothSense());
        Toggle("Bluetooth radio", s.SenseBluetooth, () => new RadioSense(Windows.Devices.Radios.RadioKind.Bluetooth));
        Toggle("USB", s.SenseUsb, () => new UsbSense());
        Toggle("Notifications", s.SenseNotifications, () => new NotifySense(_settings));
        // Phase 5 utilities that come from Windows events
        Toggle("Downloads", s.UtilDownloads, () => new DownloadSense());
        Toggle("Screenshots", s.UtilScreenshots, () => new ScreenshotSense());
        Toggle("Calendar", s.UtilCalendar, () => new CalendarSense());
    }

    void Toggle(string name, bool on, Func<ISenseSource> create)
    {
        if (on && !_running.ContainsKey(name))
        {
            try
            {
                var src = create();
                src.Start(Raise);
                _running[name] = src;
            }
            catch (Exception ex) { Log.Error(ex, "{Source} events could not start", name); }
        }
        else if (!on && _running.Remove(name, out var src))
        {
            src.Dispose();
            Log.Information("{Source} events turned off", name);
        }
    }

    void Raise(SenseEvent e)
    {
        if (_ui.CheckAccess()) _show(e);
        else _ui.BeginInvoke(DispatcherPriority.Send, () => _show(e));
    }

    public void Dispose()
    {
        foreach (var s in _running.Values) { try { s.Dispose(); } catch { } }
        _running.Clear();
    }
}
