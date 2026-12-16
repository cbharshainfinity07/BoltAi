using System.Runtime.InteropServices;
using Serilog;

namespace Bolt.Shell.Sense;

[ComImport, Guid("1CB9AD4C-DBFA-4c32-B178-C2F568A703B2"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IAudioClient
{
    [PreserveSig] int Initialize(int shareMode, int streamFlags, long bufferDuration, long periodicity, IntPtr format, IntPtr sessionGuid);
    [PreserveSig] int GetBufferSize(out uint frames);
    [PreserveSig] int GetStreamLatency(out long latency);
    [PreserveSig] int GetCurrentPadding(out uint frames);
    [PreserveSig] int IsFormatSupported(int shareMode, IntPtr format, out IntPtr closest);
    [PreserveSig] int GetMixFormat(out IntPtr format);
    [PreserveSig] int GetDevicePeriod(out long defaultPeriod, out long minPeriod);
    [PreserveSig] int Start();
    [PreserveSig] int Stop();
    [PreserveSig] int Reset();
    [PreserveSig] int SetEventHandle(IntPtr handle);
    [PreserveSig] int GetService(ref Guid iid, [MarshalAs(UnmanagedType.IUnknown)] out object service);
}

[ComImport, Guid("C8ADBD64-E71E-48a0-A4DE-185C395CD317"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IAudioCaptureClient
{
    [PreserveSig] int GetBuffer(out IntPtr data, out uint frames, out uint flags, out ulong devicePosition, out ulong qpcPosition);
    [PreserveSig] int ReleaseBuffer(uint frames);
    [PreserveSig] int GetNextPacketSize(out uint frames);
}

[ComImport, Guid("72A22D78-CDE4-431D-B8CC-843A71199B6D"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IActivateAudioInterfaceAsyncOperation
{
    [PreserveSig] int GetActivateResult(out int activateResult, [MarshalAs(UnmanagedType.IUnknown)] out object activated);
}

[ComImport, Guid("41D949AB-9862-444A-80F6-C261334DA5EB"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IActivateAudioInterfaceCompletionHandler
{
    [PreserveSig] int ActivateCompleted(IActivateAudioInterfaceAsyncOperation op);
}

/// <summary>Marker: the completion handler may be called on any thread.</summary>
[ComImport, Guid("94ea2b94-e9cc-49e0-c0ff-ee64ca8f5b90"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IAgileObject { }

/// <summary>
/// What's playing, split into 6 frequency bands (bass → vocals → highs) for the media waveform, the way Apple's
/// island bars follow the song. It listens to the default output in WASAPI loopback (the mixed sound already going
/// to the speakers), event-driven, only while media is playing. Audio is analysed in memory and dropped; nothing is
/// recorded or stored. Each band adapts to its own recent loudness, so quiet vocals still move their bars.
/// </summary>
internal sealed class AudioSpectrum : IDisposable
{
    public static AudioSpectrum Instance { get; } = new();
    public const int Bands = 6;

    const int N = 1024, Hop = 768;   // ~60 analyses a second at 48 kHz
    // band edges in Hz: bass, low-mid, low vocals, vocals, presence, highs
    static readonly float[] Edges = [50, 160, 400, 1000, 2500, 5500, 12000];
    const int AUDCLNT_STREAMFLAGS_LOOPBACK = 0x00020000, AUDCLNT_STREAMFLAGS_EVENTCALLBACK = 0x00040000;
    const uint AUDCLNT_BUFFERFLAGS_SILENT = 0x2;
    static readonly Guid IID_IAudioClient = new("1CB9AD4C-DBFA-4c32-B178-C2F568A703B2");
    static readonly Guid IID_IAudioCaptureClient = new("C8ADBD64-E71E-48a0-A4DE-185C395CD317");
    static readonly Guid FloatSub = new("00000003-0000-0010-8000-00aa00389b71");

    [DllImport("kernel32")] static extern IntPtr CreateEvent(IntPtr a, bool manual, bool initial, string? name);
    [DllImport("kernel32")] static extern uint WaitForSingleObject(IntPtr h, uint ms);
    [DllImport("kernel32")] static extern bool CloseHandle(IntPtr h);
    [DllImport("ole32")] static extern void CoTaskMemFree(IntPtr p);

    [DllImport("Mmdevapi.dll", ExactSpelling = true)]
    static extern int ActivateAudioInterfaceAsync([MarshalAs(UnmanagedType.LPWStr)] string path, ref Guid riid, IntPtr activationParams,
        IActivateAudioInterfaceCompletionHandler handler, out IActivateAudioInterfaceAsyncOperation op);

    sealed class Activation : IActivateAudioInterfaceCompletionHandler, IAgileObject
    {
        public readonly ManualResetEventSlim Done = new();
        public int ActivateCompleted(IActivateAudioInterfaceAsyncOperation op) { Done.Set(); return 0; }
    }

    const int AUDCLNT_STREAMFLAGS_AUTOCONVERTPCM = unchecked((int)0x80000000), AUDCLNT_STREAMFLAGS_SRC_DEFAULT_QUALITY = 0x08000000;

    readonly object _gate = new();
    string _app = "";
    /// <summary>Which process is being listened to (0 = everything on the default output).</summary>
    public uint ListeningTo { get; private set; }
    readonly float[] _bands = new float[Bands];
    long _bandsTs;
    Thread? _thread;
    volatile bool _want, _restart;

    AudioSpectrum() { }
    /// <summary>BOLT_NO_SPECTRUM=1 turns listening off (the bars fall back to the overall level), for comparing cost.</summary>
    static readonly bool Off = Environment.GetEnvironmentVariable("BOLT_NO_SPECTRUM") == "1";

    /// <summary>Start or stop listening (called as media starts and stops playing).</summary>
    public void SetActive(bool on)
    {
        if (Off) on = false;
        lock (_gate)
        {
            _want = on;
            if (on && _thread is null)
            {
                _thread = new Thread(Run) { IsBackground = true, Name = "Bolt spectrum", Priority = ThreadPriority.AboveNormal };
                _thread.SetApartmentState(ApartmentState.MTA);
                _thread.Start();
            }
        }
    }

    /// <summary>
    /// The followed player (its app id from Windows media controls). Only that app's audio is analysed when Windows
    /// allows it (process loopback, Windows 10 2004+), so notification sounds and other apps don't move the bars.
    /// </summary>
    public void SetApp(string appId)
    {
        if (appId == _app) return;
        _app = appId;
        _restart = true;
    }

    /// <summary>The default output changed: reopen on the new device.</summary>
    public void DeviceChanged() => _restart = true;

    /// <summary>Copies the latest band levels (0–1). False if there's no fresh data (stopped, or silent device).</summary>
    public bool Read(Span<float> dst) => Read(dst, out _, out _);

    /// <summary>Bands, seconds since the last detected beat (large if none), and overall loudness 0–1.</summary>
    public bool Read(Span<float> dst, out double beatAge, out float loud)
    {
        lock (_gate)
        {
            beatAge = _beatTs == 0 ? 99 : System.Diagnostics.Stopwatch.GetElapsedTime(_beatTs).TotalSeconds;
            loud = _loud;
            if (_thread is null || System.Diagnostics.Stopwatch.GetElapsedTime(_bandsTs).TotalMilliseconds > 250) return false;
            _bands.AsSpan().CopyTo(dst);
            return true;
        }
    }

    long _beatTs; float _loud;
    /// <summary>Beats detected since start (for logging / tests).</summary>
    public int BeatCount { get; private set; }

    void Run()
    {
        while (true)
        {
            while (_want)
            {
                _restart = false;
                try { Capture(); }
                catch (Exception ex) { Log.Warning("Spectrum capture stopped: {Msg}", ex.Message); }
                if (_want && !_restart) Thread.Sleep(500);   // device gone or changing: try again shortly
            }
            lock (_gate)
            {
                if (_want) continue;   // turned back on while stopping
                _thread = null; Array.Clear(_bands);
            }
            Log.Information("Spectrum: stopped ({Beats} beats detected since it started)", BeatCount);
            return;
        }
    }

    void Capture()
    {
        IAudioClient? client = null; IAudioCaptureClient? cap = null;
        IntPtr fmt = IntPtr.Zero, ev = IntPtr.Zero; bool freeFmt = false;
        try
        {
            uint pid = ProcessFor(_app);
            client = pid != 0 ? OpenProcessLoopback(pid, out fmt) : null;
            if (client is not null) ListeningTo = pid;
            else
            {
                ListeningTo = 0;
                client = OpenSystemLoopback(out fmt);
                freeFmt = true;
                if (client is null) return;
            }
            int channels = Marshal.ReadInt16(fmt, 2), rate = Marshal.ReadInt32(fmt, 4), bits = Marshal.ReadInt16(fmt, 14);
            int tag = (ushort)Marshal.ReadInt16(fmt, 0);
            bool isFloat = tag == 3 || (tag == 0xFFFE && Marshal.PtrToStructure<Guid>(fmt + 24) == FloatSub);
            if (!(isFloat && bits == 32) && bits != 16) { Log.Information("Spectrum: unsupported mix format ({Bits}-bit)", bits); _want = false; return; }

            int flags0 = AUDCLNT_STREAMFLAGS_LOOPBACK | AUDCLNT_STREAMFLAGS_EVENTCALLBACK;
            if (ListeningTo != 0) flags0 |= AUDCLNT_STREAMFLAGS_AUTOCONVERTPCM | AUDCLNT_STREAMFLAGS_SRC_DEFAULT_QUALITY;
            Check(client.Initialize(0, flags0, 200_000, 0, fmt, IntPtr.Zero), "initialize");
            ev = CreateEvent(IntPtr.Zero, false, false, null);
            Check(client.SetEventHandle(ev), "event");
            var ciid = IID_IAudioCaptureClient;
            Check(client.GetService(ref ciid, out var c), "capture service");
            cap = (IAudioCaptureClient)c;
            Check(client.Start(), "start");
            BeatCount = 0;
            Log.Information("Spectrum: listening to {What}", ListeningTo != 0 ? $"{_app} only (process {ListeningTo})" : "everything on the default output");

            var ring = new float[N];
            int filled = 0, sinceFft = 0;
            var an = new Analyzer(rate);
            var fbuf = new float[4096]; var sbuf = new short[0];
            while (_want && !_restart)
            {
                // loopback only signals while something renders; the timeout notices silence and stop requests
                WaitForSingleObject(ev, 100);
                while (cap.GetNextPacketSize(out uint packet) == 0 && packet > 0)
                {
                    Check(cap.GetBuffer(out var data, out uint frames, out uint flags, out _, out _), "buffer");
                    bool silent = (flags & AUDCLNT_BUFFERFLAGS_SILENT) != 0;
                    int count = (int)frames * channels;
                    if (!silent)
                    {
                        if (isFloat) { if (fbuf.Length < count) fbuf = new float[count]; Marshal.Copy(data, fbuf, 0, count); }
                        else { if (sbuf.Length < count) { sbuf = new short[count]; fbuf = new float[count]; } Marshal.Copy(data, sbuf, 0, count); for (int i = 0; i < count; i++) fbuf[i] = sbuf[i] / 32768f; }
                    }
                    for (int f = 0; f < frames; f++)
                    {
                        float s = 0;
                        if (!silent)
                        {
                            int o0 = f * channels;
                            for (int ch = 0; ch < channels; ch++) s += fbuf[o0 + ch];
                            s /= channels;
                        }
                        ring[filled % N] = s; filled++;
                        if (++sinceFft >= Hop && filled >= N)
                        {
                            sinceFft = 0;
                            an.Run(ring, filled % N);
                            lock (_gate)
                            {
                                an.Out.CopyTo(_bands, 0); _loud = an.Loud;
                                _bandsTs = System.Diagnostics.Stopwatch.GetTimestamp();
                                if (an.Beat) { _beatTs = _bandsTs; BeatCount++; }
                            }
                        }
                    }
                    cap.ReleaseBuffer(frames);
                }
            }
            client.Stop();
        }
        finally
        {
            if (cap is not null) Marshal.ReleaseComObject(cap);
            if (client is not null) Marshal.ReleaseComObject(client);
            if (fmt != IntPtr.Zero) { if (freeFmt) CoTaskMemFree(fmt); else Marshal.FreeHGlobal(fmt); }
            if (ev != IntPtr.Zero) CloseHandle(ev);
        }
    }

    static IAudioClient? OpenSystemLoopback(out IntPtr fmt)
    {
        fmt = IntPtr.Zero;
        var en = (IMMDeviceEnumerator)new MMDeviceEnumeratorComObject();
        try
        {
            if (en.GetDefaultAudioEndpoint(CoreAudio.eRender, CoreAudio.eMultimedia, out var dev) != 0 || dev is null) return null;
            try
            {
                var iid = IID_IAudioClient;
                Check(dev.Activate(ref iid, CoreAudio.CLSCTX_ALL, IntPtr.Zero, out var o), "activate");
                var client = (IAudioClient)o;
                Check(client.GetMixFormat(out fmt), "mix format");
                return client;
            }
            finally { Marshal.ReleaseComObject(dev); }
        }
        finally { Marshal.ReleaseComObject(en); }
    }

    /// <summary>One process's audio (and its child processes', e.g. a browser's audio service). Null if refused.</summary>
    static IAudioClient? OpenProcessLoopback(uint pid, out IntPtr fmt)
    {
        fmt = IntPtr.Zero;
        IntPtr pars = Marshal.AllocHGlobal(12), pv = Marshal.AllocHGlobal(24);
        try
        {
            // AUDIOCLIENT_ACTIVATION_PARAMS { PROCESS_LOOPBACK, pid, INCLUDE_TARGET_PROCESS_TREE }
            Marshal.WriteInt32(pars, 0, 1); Marshal.WriteInt32(pars, 4, (int)pid); Marshal.WriteInt32(pars, 8, 0);
            // PROPVARIANT VT_BLOB { cbSize, pBlobData }
            for (int i = 0; i < 24; i += 4) Marshal.WriteInt32(pv, i, 0);
            Marshal.WriteInt16(pv, 0, 65); Marshal.WriteInt32(pv, 8, 12); Marshal.WriteIntPtr(pv, 16, pars);
            var done = new Activation();
            var iid = IID_IAudioClient;
            int hr = ActivateAudioInterfaceAsync("VAD\\Process_Loopback", ref iid, pv, done, out var op);
            if (hr < 0 || !done.Done.Wait(2000)) { Log.Information("Spectrum: per-app capture unavailable (0x{Hr:X8})", hr); return null; }
            op.GetActivateResult(out int ahr, out var obj);
            Marshal.ReleaseComObject(op);
            if (ahr < 0 || obj is null) { Log.Information("Spectrum: per-app capture refused (0x{Hr:X8})", ahr); return null; }
            // process loopback has no mix format of its own: ask for 48 kHz stereo float
            fmt = Marshal.AllocHGlobal(18);
            Marshal.WriteInt16(fmt, 0, 3); Marshal.WriteInt16(fmt, 2, 2); Marshal.WriteInt32(fmt, 4, 48000);
            Marshal.WriteInt32(fmt, 8, 48000 * 8); Marshal.WriteInt16(fmt, 12, 8); Marshal.WriteInt16(fmt, 14, 32); Marshal.WriteInt16(fmt, 16, 0);
            return (IAudioClient)obj;
        }
        catch (Exception ex) { Log.Information("Spectrum: per-app capture failed: {Msg}", ex.Message); return null; }
        finally { Marshal.FreeHGlobal(pars); Marshal.FreeHGlobal(pv); }
    }

    /// <summary>
    /// Process to listen to for a media app id: "Spotify.exe" → spotify, "Chrome" → chrome, packaged ids by their
    /// app part. Several processes of one app (browsers): the oldest, which is the parent of the others. 0 = unknown.
    /// </summary>
    static uint ProcessFor(string appId)
    {
        if (appId.Length == 0) return 0;
        string a = appId;
        int bang = a.LastIndexOf('!');
        string name = bang >= 0 ? a[(bang + 1)..] : a;
        if (name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) name = name[..^4];
        name = name.ToLowerInvariant() switch
        {
            "308046b0af4a39cb" => "firefox",
            "microsoft.zunemusic" or "app" when a.Contains("ZuneMusic") => "Microsoft.Media.Player",
            var n => n,
        };
        try
        {
            var procs = System.Diagnostics.Process.GetProcessesByName(name);
            try
            {
                System.Diagnostics.Process? best = null; DateTime bestStart = DateTime.MaxValue;
                foreach (var p in procs)
                {
                    try { var st = p.StartTime; if (st < bestStart) { bestStart = st; best = p; } } catch { }
                }
                return best is null ? 0 : (uint)best.Id;
            }
            finally { foreach (var p in procs) p.Dispose(); }
        }
        catch { return 0; }
    }

    static void Check(int hr, string what) { if (hr < 0) throw new InvalidOperationException($"{what} failed (0x{hr:X8})"); }

    /// <summary>Hann-windowed FFT → 6 log-spaced bands → per-band adaptive 0–1 level.</summary>
    sealed class Analyzer
    {
        readonly float[] _win = new float[N], _re = new float[N], _im = new float[N];
        readonly int[] _lo = new int[Bands], _hi = new int[Bands];
        readonly float[] _ceil = new float[Bands];
        float _loudCeil = -40;
        public readonly float[] Out = new float[Bands];
        public float Loud;
        /// <summary>This analysis landed on a beat (a jump in low-frequency energy well above its recent average).</summary>
        public bool Beat;
        float[] _prevLow = [];
        float _fluxMean, _fluxVar, _sinceBeat = 9;
        int _lowHi;
        readonly float _hopSec;

        public Analyzer(int rate)
        {
            for (int i = 0; i < N; i++) _win[i] = 0.5f - 0.5f * MathF.Cos(2 * MathF.PI * i / (N - 1));
            float binHz = (float)rate / N;
            for (int b = 0; b < Bands; b++)
            {
                _lo[b] = Math.Max(1, (int)(Edges[b] / binHz));
                _hi[b] = Math.Max(_lo[b] + 1, Math.Min(N / 2, (int)(Edges[b + 1] / binHz)));
                _ceil[b] = -40;
            }
            _hopSec = (float)Hop / rate;
            _lowHi = Math.Min(N / 2, (int)(180 / binHz) + 1);   // kick drum and bass: up to ~180 Hz
            _prevLow = new float[_lowHi];
        }

        public void Run(float[] ring, int start)
        {
            for (int i = 0; i < N; i++) { _re[i] = ring[(start + i) % N] * _win[i]; _im[i] = 0; }
            Fft(_re, _im);
            float total = 0;
            Span<float> rel = stackalloc float[Bands];
            for (int b = 0; b < Bands; b++)
            {
                float sum = 0;
                for (int k = _lo[b]; k < _hi[b]; k++) sum += _re[k] * _re[k] + _im[k] * _im[k];
                total += sum;
                float db = 10 * MathF.Log10(sum / (_hi[b] - _lo[b]) + 1e-12f);
                // each band follows its own recent peak (falls ~6 dB/s), and shows the top 30 dB below it
                _ceil[b] = Math.Max(db, _ceil[b] - 6 * _hopSec);
                rel[b] = db < -75 ? 0 : Math.Clamp((db - (_ceil[b] - 30)) / 30, 0, 1);
            }
            // overall loudness against the song's recent loudest moment: quiet passages lower every bar, beats lift them
            float tdb = 10 * MathF.Log10(total + 1e-12f);
            _loudCeil = Math.Max(tdb, _loudCeil - 4 * _hopSec);
            float loud = tdb < -70 ? 0 : Math.Clamp((tdb - (_loudCeil - 24)) / 24, 0, 1);
            Loud = loud;

            // beat: spectral flux of the low bins (how much the kick/bass rose since the last analysis), against its
            // own running mean + 1.5 standard deviations, at most ~3.5 beats a second
            float flux = 0;
            for (int k = 1; k < _lowHi; k++)
            {
                float mag = MathF.Log10(1e-9f + _re[k] * _re[k] + _im[k] * _im[k]);
                flux += Math.Max(0, mag - _prevLow[k]);
                _prevLow[k] = mag;
            }
            _sinceBeat += _hopSec;
            float a = Math.Min(1, _hopSec / 1.5f);
            float dev = flux - _fluxMean;
            Beat = loud > 0.15f && _sinceBeat > 0.28f && dev > 1.5f * MathF.Sqrt(_fluxVar) && flux > 0.5f;
            if (Beat) _sinceBeat = 0;
            _fluxMean += a * dev; _fluxVar = (1 - a) * (_fluxVar + a * dev * dev);

            for (int b = 0; b < Bands; b++)
            {
                float v = rel[b] * (0.35f + 0.65f * loud);
                Out[b] = v * v * (3 - 2 * v);   // smoothstep: settle low between beats, snap up on them
            }
        }

        static void Fft(float[] re, float[] im)
        {
            int n = re.Length;
            for (int i = 1, j = 0; i < n; i++)
            {
                int bit = n >> 1;
                for (; (j & bit) != 0; bit >>= 1) j ^= bit;
                j ^= bit;
                if (i < j) { (re[i], re[j]) = (re[j], re[i]); (im[i], im[j]) = (im[j], im[i]); }
            }
            for (int len = 2; len <= n; len <<= 1)
            {
                float ang = -2 * MathF.PI / len;
                float wr = MathF.Cos(ang), wi = MathF.Sin(ang);
                for (int i = 0; i < n; i += len)
                {
                    float cr = 1, ci = 0;
                    for (int k = 0; k < len / 2; k++)
                    {
                        int a = i + k, b = a + len / 2;
                        float tr = re[b] * cr - im[b] * ci, ti = re[b] * ci + im[b] * cr;
                        re[b] = re[a] - tr; im[b] = im[a] - ti;
                        re[a] += tr; im[a] += ti;
                        float ncr = cr * wr - ci * wi; ci = cr * wi + ci * wr; cr = ncr;
                    }
                }
            }
        }
    }

    public void Dispose() => SetActive(false);
}
