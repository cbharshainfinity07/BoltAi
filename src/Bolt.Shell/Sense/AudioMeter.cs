using System.Runtime.InteropServices;
using Serilog;

namespace Bolt.Shell.Sense;

/// <summary>
/// Peak level of the default output device (what you hear, all apps mixed), for the media waveform. Read by the
/// renderer only while it is already drawing a playing waveform, so it adds no wake-ups of its own. Follows
/// default-device changes through the endpoint notification callback.
/// </summary>
internal sealed class AudioMeter : IMMNotificationClient, IDisposable
{
    public static AudioMeter? Instance { get; private set; }

    readonly IMMDeviceEnumerator _enum;
    IAudioMeterInformation? _meter;
    readonly object _gate = new();

    /// <summary>Friendly name of the default output device.</summary>
    public string DeviceName { get; private set; } = "";
    public event Action? DeviceChanged;

    public AudioMeter()
    {
        _enum = (IMMDeviceEnumerator)new MMDeviceEnumeratorComObject();
        Bind();
        _enum.RegisterEndpointNotificationCallback(this);
        Instance = this;
    }

    void Bind()
    {
        lock (_gate)
        {
            if (_meter is not null) { Marshal.ReleaseComObject(_meter); _meter = null; }
            if (_enum.GetDefaultAudioEndpoint(CoreAudio.eRender, CoreAudio.eMultimedia, out var dev) != 0 || dev is null) { DeviceName = ""; return; }
            try
            {
                DeviceName = CoreAudio.FriendlyName(dev);
                var iid = CoreAudio.IID_IAudioMeterInformation;
                if (dev.Activate(ref iid, CoreAudio.CLSCTX_ALL, IntPtr.Zero, out var o) == 0) _meter = (IAudioMeterInformation)o;
            }
            finally { Marshal.ReleaseComObject(dev); }
        }
    }

    /// <summary>0–1 peak of the current audio buffer; 0 if unavailable.</summary>
    public float Peak()
    {
        lock (_gate)
        {
            if (_meter is null) return 0;
            return _meter.GetPeakValue(out float p) == 0 ? Math.Clamp(p, 0, 1) : 0;
        }
    }

    int IMMNotificationClient.OnDefaultDeviceChanged(int dataFlow, int role, string? id)
    {
        if (dataFlow != CoreAudio.eRender || role != CoreAudio.eMultimedia) return 0;
        // don't re-enter Core Audio on its notification thread
        ThreadPool.QueueUserWorkItem(_ =>
        {
            try { Bind(); DeviceChanged?.Invoke(); } catch (Exception ex) { Log.Warning(ex, "Audio meter rebind failed"); }
        });
        return 0;
    }
    int IMMNotificationClient.OnDeviceStateChanged(string id, int state) => 0;
    int IMMNotificationClient.OnDeviceAdded(string id) => 0;
    int IMMNotificationClient.OnDeviceRemoved(string id) => 0;
    int IMMNotificationClient.OnPropertyValueChanged(string id, PropertyKey key) => 0;

    public void Dispose()
    {
        if (Instance == this) Instance = null;
        try { _enum.UnregisterEndpointNotificationCallback(this); } catch { }
        lock (_gate) { if (_meter is not null) { Marshal.ReleaseComObject(_meter); _meter = null; } }
        Marshal.ReleaseComObject(_enum);
    }
}
