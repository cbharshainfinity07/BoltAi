using System.Runtime.InteropServices;
using Serilog;

namespace Bolt.Shell.Sense;

/// <summary>
/// Which processes have an active audio stream on the default output device, from Core Audio session events
/// (session created, state active/inactive, disconnected). Used for players that don't publish to Windows media
/// controls (VLC 3): their stream stops when they pause. Created on a pool (MTA) thread, as Core Audio requires.
/// </summary>
internal sealed class AudioSessions : IAudioSessionNotification, IDisposable
{
    sealed class Watch(AudioSessions owner, IAudioSessionControl2 ctl, uint pid) : IAudioSessionEvents
    {
        public readonly IAudioSessionControl2 Ctl = ctl;
        public readonly uint Pid = pid;
        public bool Active;
        public int OnStateChanged(int state) { Active = state == 1; owner.Update(Pid); return 0; }
        public int OnSessionDisconnected(int reason) { Active = false; owner.Update(Pid); return 0; }
        public int OnDisplayNameChanged(string name, ref Guid ctx) => 0;
        public int OnIconPathChanged(string path, ref Guid ctx) => 0;
        public int OnSimpleVolumeChanged(float volume, int mute, ref Guid ctx) => 0;
        public int OnChannelVolumeChanged(uint count, IntPtr volumes, uint changed, ref Guid ctx) => 0;
        public int OnGroupingParamChanged(ref Guid g, ref Guid ctx) => 0;
    }

    static readonly Guid IID_IAudioSessionManager2 = new("77AA99A0-1BD6-484F-8BC7-2C654C9A9B6F");
    readonly object _gate = new();
    readonly List<Watch> _watches = new();
    IAudioSessionManager2? _mgr;

    /// <summary>A process's audio went active or inactive (pool thread).</summary>
    public event Action<uint, bool>? Changed;

    public static AudioSessions Create() => Task.Run(() => { var a = new AudioSessions(); a.Bind(); return a; }).Result;

    public bool IsActive(uint pid) { lock (_gate) return _watches.Any(w => w.Pid == pid && w.Active); }

    /// <summary>(Re)bind to the default output device; call again when it changes.</summary>
    public void Bind()
    {
        lock (_gate)
        {
            Release();
            var en = (IMMDeviceEnumerator)new MMDeviceEnumeratorComObject();
            try
            {
                if (en.GetDefaultAudioEndpoint(CoreAudio.eRender, CoreAudio.eMultimedia, out var dev) != 0 || dev is null) return;
                var iid = IID_IAudioSessionManager2;
                int hr = dev.Activate(ref iid, CoreAudio.CLSCTX_ALL, IntPtr.Zero, out var o);
                Marshal.ReleaseComObject(dev);
                if (hr != 0) return;
                _mgr = (IAudioSessionManager2)o;
                // enumerating first is what starts session-created notifications
                if (_mgr.GetSessionEnumerator(out var e) == 0)
                {
                    e.GetCount(out int n);
                    for (int i = 0; i < n; i++) if (e.GetSession(i, out var s) == 0) Add(s);
                    Marshal.ReleaseComObject(e);
                }
                _mgr.RegisterSessionNotification(this);
            }
            finally { Marshal.ReleaseComObject(en); }
        }
    }

    void Add(IAudioSessionControl2 s)
    {
        if (s.GetProcessId(out uint pid) != 0 || pid == 0) { Marshal.ReleaseComObject(s); return; }
        var w = new Watch(this, s, pid);
        w.Active = s.GetState(out int st) == 0 && st == 1;
        s.RegisterAudioSessionNotification(w);
        _watches.Add(w);
    }

    int IAudioSessionNotification.OnSessionCreated(object session)
    {
        if (session is IAudioSessionControl2 s)
        {
            uint pid;
            lock (_gate) { Add(s); pid = _watches.Count > 0 ? _watches[^1].Pid : 0; }
            if (pid != 0) Update(pid);
        }
        return 0;
    }

    void Update(uint pid)
    {
        try { Changed?.Invoke(pid, IsActive(pid)); } catch (Exception ex) { Log.Warning(ex, "Audio session handler failed"); }
    }

    void Release()
    {
        foreach (var w in _watches)
        {
            try { w.Ctl.UnregisterAudioSessionNotification(w); Marshal.ReleaseComObject(w.Ctl); } catch { }
        }
        _watches.Clear();
        if (_mgr is not null)
        {
            try { _mgr.UnregisterSessionNotification(this); Marshal.ReleaseComObject(_mgr); } catch { }
            _mgr = null;
        }
    }

    public void Dispose() { lock (_gate) Release(); }
}
