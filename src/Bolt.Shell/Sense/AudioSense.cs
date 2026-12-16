using System.Runtime.InteropServices;
using Bolt.Shell.Core;
using Serilog;

namespace Bolt.Shell.Sense;

/// <summary>
/// Volume and mute of the default output device, via the Core Audio endpoint volume callback.
/// Follows default-device changes. Note: Windows still shows its own volume pop-up; there is no supported way to hide it.
/// </summary>
public sealed class AudioSense : ISenseSource, IAudioEndpointVolumeCallback, IMMNotificationClient
{
    public string Name => "Volume";
    Action<SenseEvent>? _raise;
    SynchronizationContext? _ui;
    IMMDeviceEnumerator? _enum;
    IAudioEndpointVolume? _vol;
    string _deviceName = "";
    /// <summary>Friendly name of the default output device (shown on the media player).</summary>
    public static string CurrentDevice { get; private set; } = "";
    float _lastVol = -1; bool _lastMute;
    /// <summary>Raised (Core Audio thread) on every level or mute change, including Bolt's own.</summary>
    public static event Action<float, bool>? Changed;
    /// <summary>Last known level and mute of the default output.</summary>
    public static (float Level, bool Muted) Current { get; private set; } = (-1, false);

    public void Start(Action<SenseEvent> raise)
    {
        _raise = raise;
        _ui = SynchronizationContext.Current;
        _enum = (IMMDeviceEnumerator)new MMDeviceEnumeratorComObject();
        _enum.RegisterEndpointNotificationCallback(this);
        Bind();
    }

    void Bind()
    {
        Unbind();
        if (_enum!.GetDefaultAudioEndpoint(CoreAudio.eRender, CoreAudio.eMultimedia, out var device) != 0 || device is null)
        {
            Log.Information("Volume sense: no default output device");
            return;
        }
        try
        {
            _deviceName = CoreAudio.FriendlyName(device);
            CurrentDevice = _deviceName;
            var iid = CoreAudio.IID_IAudioEndpointVolume;
            if (device.Activate(ref iid, CoreAudio.CLSCTX_ALL, IntPtr.Zero, out var obj) != 0) return;
            _vol = (IAudioEndpointVolume)obj;
            _vol.GetMasterVolumeLevelScalar(out _lastVol);
            _vol.GetMute(out _lastMute);
            Current = (_lastVol, _lastMute);
            _vol.RegisterControlChangeNotify(this);
            Log.Information("Volume sense bound to {Device}", _deviceName);
        }
        finally { Marshal.ReleaseComObject(device); }
    }

    void Unbind()
    {
        if (_vol is null) return;
        try { _vol.UnregisterControlChangeNotify(this); } catch { }
        Marshal.ReleaseComObject(_vol);
        _vol = null;
    }

    // Called on a Core Audio thread.
    int IAudioEndpointVolumeCallback.OnNotify(IntPtr data)
    {
        long ts = SenseClock.Now;
        try
        {
            bool muted = Marshal.ReadInt32(data, 16) != 0;
            float vol = BitConverter.Int32BitsToSingle(Marshal.ReadInt32(data, 20));
            if (Math.Abs(vol - _lastVol) < 0.0005f && muted == _lastMute) return 0;
            _lastVol = vol; _lastMute = muted;
            Current = (vol, muted);
            Changed?.Invoke(vol, muted);
            // changes made by Bolt's own slider carry its context tag: the slider already shows them
            var ctx = new Guid(ReadGuid(data));
            if (ctx == VolumeControl.Context) return 0;
            int pct = (int)Math.Round(vol * 100);
            var content = IslandContent.Card(IslandStateId.Volume, muted ? "Muted" : "Volume", _deviceName, vol, muted, badge: pct.ToString());
            _raise?.Invoke(new SenseEvent(Name, content, TimeSpan.FromSeconds(1.5), ts, muted ? "Muted" : $"Volume {pct}%"));
        }
        catch (Exception ex) { Log.Warning(ex, "Volume notification failed"); }
        return 0;
    }

    static byte[] ReadGuid(IntPtr p) { var b = new byte[16]; Marshal.Copy(p, b, 0, 16); return b; }

    int IMMNotificationClient.OnDefaultDeviceChanged(int flow, int role, string? id)
    {
        if (flow == CoreAudio.eRender && role == CoreAudio.eMultimedia)
            _ui?.Post(_ => { try { Bind(); } catch (Exception ex) { Log.Warning(ex, "Volume rebind failed"); } }, null);
        return 0;
    }
    int IMMNotificationClient.OnDeviceStateChanged(string id, int state) => 0;
    int IMMNotificationClient.OnDeviceAdded(string id) => 0;
    int IMMNotificationClient.OnDeviceRemoved(string id) => 0;
    int IMMNotificationClient.OnPropertyValueChanged(string id, PropertyKey key) => 0;

    public void Dispose()
    {
        Unbind();
        if (_enum is not null)
        {
            try { _enum.UnregisterEndpointNotificationCallback(this); } catch { }
            Marshal.ReleaseComObject(_enum);
            _enum = null;
        }
    }
}
