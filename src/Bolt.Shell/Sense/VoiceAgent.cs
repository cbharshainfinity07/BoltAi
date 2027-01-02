using System.Diagnostics;
using System.IO;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Windows.Threading;
using Bolt.Shell.Core;
using Serilog;

namespace Bolt.Shell.Sense;

/// <summary>
/// The Python voice agent (agent/bolt_agent.py) as a child process. It talks JSON lines over its own stdin/stdout,
/// so nothing is reachable from outside this process tree (no ports, no named pipe). Events arrive on the UI thread.
/// Started on first use; with no wake-word model it quits after <see cref="IdleExit"/> unused.
/// </summary>
public sealed class VoiceAgent : IDisposable
{
    public static readonly TimeSpan IdleExit = TimeSpan.FromMinutes(10);

    readonly Dispatcher _ui;
    readonly DispatcherTimer _idle;
    Process? _proc;
    StreamWriter? _in;
    bool _ready;
    readonly List<string> _pending = [];
    StreamWriter? _log;
    int _matchId;
    readonly Dictionary<int, Action<string[]>> _matchWaiting = [];

    public bool Running => _proc is { HasExited: false };
    public bool Ready => _ready && Running;
    public bool WakeWord { get; private set; }
    /// <summary>Wanted: keep listening for "Hey Bolt" (only when the model exists).</summary>
    public bool WantWake { get; set; }
    /// <summary>Dev only (SettingsStore.Testing): the agent hears voice-test.wav from the data folder as if it were the microphone.</summary>
    public bool TestMic { get; set; }

    public event Action? ReadyChanged, Wake, Spoken, Exited, NotForMe;
    public event Action<string>? StateChanged, Error;
    public event Action<string, int>? Heard;
    /// <summary>What the last thing heard may have been instead, when it was close (agent/two_minds.py, others).</summary>
    public IReadOnlyList<string> Maybe { get; private set; } = [];
    /// <summary>There's no microphone, or Windows doesn't let Bolt use it. The agent carries on by itself when there is one (agent/microphone.py).</summary>
    public bool NoMicrophone { get; private set; }
    public event Action? MicChanged;
    /// <summary>A phone's voice, by its number: the sentence is over; what was said; a piece of the spoken answer (rate, base64, last).</summary>
    public event Action<int>? PhoneStop;
    public event Action<int, string, int>? PhoneHeard;
    public event Action<int, int, string, bool>? PhoneSound;

    public VoiceAgent(Dispatcher ui)
    {
        _ui = ui;
        _idle = new DispatcherTimer { Interval = IdleExit };
        _idle.Tick += (_, _) => { _idle.Stop(); if (!WakeWord) { Log.Information("Voice: agent idle {Min} min, stopping", IdleExit.TotalMinutes); Stop(); } };
    }

    /// <summary>agent/ beside Bolt.exe (installed) or next to the source tree (walks up from the app folder), or null if it isn't there.</summary>
    public static string? AgentDir()
    {
        for (var d = new DirectoryInfo(AppContext.BaseDirectory); d is not null; d = d.Parent)
        {
            var p = Path.Combine(d.FullName, "agent");
            if (File.Exists(Path.Combine(p, "bolt_agent.py"))) return p;
        }
        return null;
    }

    /// <summary>The voice agent's own Python: agent\.venv for developers, agent\python when the installer put it there.</summary>
    static string? Python(string dir) =>
        new[] { Path.Combine(dir, ".venv", "Scripts", "python.exe"), Path.Combine(dir, "python", "python.exe") }.FirstOrDefault(File.Exists);

    public static string WakeModelPath(string dir) => Path.Combine(dir, "models", "hey_bolt.onnx");

    /// <summary>Why voice can't start, or null if it can.</summary>
    public static string? Problem()
    {
        var dir = AgentDir();
        if (dir is null) return "The voice agent folder wasn't found";
        if (Python(dir) is null) return "Bolt's voice files are missing; install Bolt again (developers: agent\\.venv)";
        if (!Directory.Exists(Path.Combine(dir, "models", "whisper-small.en"))) return "The speech models are missing; install Bolt again (developers: run agent\\setup_models.py)";
        return null;
    }

    public bool Start()
    {
        if (Running) return true;
        var dir = AgentDir();
        if (Problem() is { } why || dir is null) { Log.Warning("Voice: {Why}", Problem()); return false; }
        bool wake = WantWake && File.Exists(WakeModelPath(dir));
        var psi = new ProcessStartInfo(Python(dir)!)
        {
            WorkingDirectory = dir,
            UseShellExecute = false, CreateNoWindow = true,
            RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8, StandardErrorEncoding = Encoding.UTF8,
        };
        foreach (var a in new[] { "-I", "-u", Path.Combine(dir, "bolt_agent.py") }) psi.ArgumentList.Add(a);
        if (wake) psi.ArgumentList.Add("--wake");
        psi.Environment["PYTHONIOENCODING"] = "utf-8";
        psi.Environment.Remove("BOLT_TEST_MIC");
        if (TestMic) psi.Environment["BOLT_TEST_MIC"] = SettingsStore.DataDir;
        psi.Environment["HF_HUB_OFFLINE"] = "1";   // never fetch anything at run time
        try
        {
            _ready = false;
            var p = Process.Start(psi)!;
            _proc = p;
            _in = new StreamWriter(p.StandardInput.BaseStream, new UTF8Encoding(false)) { AutoFlush = true, NewLine = "\n" };
            try
            {
                var logPath = Path.Combine(SettingsStore.DataDir, "logs", "voice-agent.log");
                if (File.Exists(logPath)) File.Move(logPath, Path.ChangeExtension(logPath, ".before.log"), true);     // why it woke, after a restart too
                _log = new StreamWriter(new FileStream(logPath, FileMode.Create, FileAccess.Write, FileShare.Read)) { AutoFlush = true };
            }
            catch { _log = null; }
            new Thread(() => ReadOut(p)) { IsBackground = true, Name = "voice-out" }.Start();
            new Thread(() => ReadErr(p)) { IsBackground = true, Name = "voice-err" }.Start();
            p.EnableRaisingEvents = true;
            p.Exited += (_, _) => _ui.BeginInvoke(() =>
            {
                if (_proc != p) return;
                Log.Information("Voice: agent exited ({Code})", SafeExit(p));
                _proc = null; _ready = false; WakeWord = false; _pending.Clear(); FailMatches();
                _log?.Dispose(); _log = null;
                Exited?.Invoke();
                if (WantWake) ComeBack();
            });
            Log.Information("Voice: agent started (pid {Pid}, wake word {Wake})", p.Id, wake);
            return true;
        }
        catch (Exception ex) { Log.Warning(ex, "Voice: couldn't start the agent"); _proc = null; return false; }
    }

    int _falls; DateTime _fell;

    /// <summary>It ended by itself (crashed, or somebody ended it): without it nobody hears "Hey Bolt" any more, and until 2027-01-02 that stayed so until
    /// Bolt was restarted. So start it again: after 1 second, then 4, 9 ... up to 5 minutes if it keeps falling.</summary>
    void ComeBack()
    {
        _falls = DateTime.UtcNow - _fell > TimeSpan.FromMinutes(15) ? 1 : _falls + 1;
        _fell = DateTime.UtcNow;
        var t = new DispatcherTimer(DispatcherPriority.Background, _ui) { Interval = TimeSpan.FromSeconds(Math.Min(300, _falls * _falls)) };
        t.Tick += (_, _) => { t.Stop(); if (WantWake && !Running) { Log.Warning("Voice: starting the agent again, it had stopped ({N})", _falls); Start(); } };
        t.Start();
    }

    static int SafeExit(Process p) { try { return p.ExitCode; } catch { return -1; } }

    void ReadOut(Process p)
    {
        try
        {
            string? line;
            while ((line = p.StandardOutput.ReadLine()) is not null)
            {
                JsonNode? n;
                try { n = JsonNode.Parse(line); } catch { continue; }
                if (n is null) continue;
                var msg = n;
                _ui.BeginInvoke(() => { if (_proc == p) OnMessage(msg); });
            }
        }
        catch (Exception ex) { Log.Debug(ex, "Voice: stdout reader ended"); }
    }

    void ReadErr(Process p)
    {
        try
        {
            string? line;
            while ((line = p.StandardError.ReadLine()) is not null) _log?.WriteLine(line);
        }
        catch { }
    }

    void OnMessage(JsonNode m)
    {
        string t = (string?)m["t"] ?? "";
        switch (t)
        {
            case "ready":
                _ready = true;
                WakeWord = (bool?)m["wake"] ?? false;
                NaturalVoices = m["voices"]?.AsArray().Select(v => (string?)v ?? "").Where(v => v.Length > 0).ToArray() ?? [];
                Log.Information("Voice: agent ready (wake word {Wake}, natural voices {N})", WakeWord, NaturalVoices.Length);
                foreach (var s in _pending) _in?.WriteLine(s);
                _pending.Clear();
                if (_sayWhenReady is { } w) { _sayWhenReady = null; Say(w.Text, w.Voice); }
                ReadyChanged?.Invoke();
                Touch();
                break;
            case "level": VoiceLevel.Value = (float?)(double?)m["v"] ?? 0; break;
            case "state": StateChanged?.Invoke((string?)m["s"] ?? ""); break;
            case "wake": Wake?.Invoke(); break;
            case "mic":
                bool gone = (bool?)m["ok"] == false;
                if (gone != NoMicrophone) Log.Information("Voice: {What}", gone ? "no microphone" : "a microphone is there now");
                NoMicrophone = gone;
                MicChanged?.Invoke();
                break;
            case "notme": NotForMe?.Invoke(); break;
            case "heard":
                Maybe = [.. (m["maybe"] as JsonArray ?? []).Select(x => (string?)x ?? "").Where(x => x.Length > 0).Take(2)];
                Heard?.Invoke((string?)m["text"] ?? "", (int?)m["ms"] ?? 0); break;
            case "spoken":
                if ((bool?)m["failed"] == true && _lastText is { } again)
                {
                    Log.Information("Voice: natural voice unavailable, using a Windows voice");
                    _lastText = null;
                    SayWindows(again, Speech.WindowsDefault, _sayGen);
                    break;
                }
                Spoken?.Invoke();
                break;
            case "phone_stop": PhoneStop?.Invoke((int?)m["id"] ?? 0); break;
            case "phone_heard": PhoneHeard?.Invoke((int?)m["id"] ?? 0, (string?)m["text"] ?? "", (int?)m["ms"] ?? 0); break;
            case "phone_sound": PhoneSound?.Invoke((int?)m["id"] ?? 0, (int?)m["rate"] ?? 0, (string?)m["b"] ?? "", (bool?)m["last"] ?? true); break;
            case "matched":
                if (_matchWaiting.Remove((int?)m["id"] ?? -1, out var done))
                    done(m["results"]?.AsArray().Select(r => (string?)r?["phrase"] ?? "").ToArray() ?? []);
                break;
            case "error" when ((string?)m["msg"] ?? "").StartsWith("natural voice"):
                Log.Warning("Voice agent: {Msg}", (string?)m["msg"]);   // not fatal: replies fall back to a Windows voice
                break;
            case "error":
                Log.Warning("Voice agent: {Msg}", (string?)m["msg"]);
                Error?.Invoke((string?)m["msg"] ?? "error");
                break;
        }
    }

    void Send(object msg)
    {
        var s = JsonSerializer.Serialize(msg);
        if (!Running) return;
        if (!_ready) { _pending.Add(s); return; }
        try { _in?.WriteLine(s); } catch (Exception ex) { Log.Debug(ex, "Voice: write failed"); }
    }

    void FailMatches()
    {
        var waiting = _matchWaiting.Values.ToList(); _matchWaiting.Clear();
        foreach (var d in waiting) d([]);
    }

    void Touch() { _idle.Stop(); if (!WakeWord) _idle.Start(); }

    public void Listen() { Touch(); Send(new { t = "listen" }); }
    public void Cancel() { VoiceLevel.Value = 0; _sayGen++; Send(new { t = "cancel" }); }

    /// <summary>The reply voice from Settings (see <see cref="Speech"/>: "" = default, "natural:af_heart", or a Windows voice id).</summary>
    public Func<string>? VoiceId { get; set; }
    /// <summary>Natural voices the agent has (agent/models/kokoro/voices); empty until it is ready, or if not installed.</summary>
    public string[] NaturalVoices { get; private set; } = [];
    int _sayGen;
    string? _lastText;
    (string Text, string Voice)? _sayWhenReady;

    /// <summary>
    /// Speaks a reply. A natural voice is made and played by the agent (Kokoro); a Windows voice is made here
    /// (<see cref="Speech"/>) and played by the agent. Either way the level bars and "Hey Bolt" to cut it off work.
    /// If the natural voice can't speak, the agent says so before any sound and a Windows voice is used instead.
    /// </summary>
    public void Say(string text, string? voice = null)
    {
        Touch();
        string spoken = SpokenText.For(text);   // "29°C" → "29 degrees Celsius", "4:30 PM" → "four thirty p.m."
        if (spoken != text) { Log.Information("Voice: said as “{Spoken}”", spoken); text = spoken; }
        int gen = ++_sayGen;
        voice ??= VoiceId?.Invoke() ?? "";
        if (Running && !_ready) { _sayWhenReady = (text, voice); return; }   // natural voices are known once it's ready
        if (Speech.Natural(voice, NaturalVoices) is { } natural)
        {
            _lastText = text;
            Send(new { t = "say", text, voice = natural });
            return;
        }
        _lastText = null;
        SayWindows(text, voice, gen);
    }

    async void SayWindows(string text, string voice, int gen)
    {
        var wav = await Task.Run(() => Speech.WavAsync(text, voice));
        if (gen != _sayGen) return;
        if (wav is null || !Running) { Spoken?.Invoke(); return; }   // nothing to play: move on as if it was said
        Send(new { t = "say", wav = Convert.ToBase64String(wav) });
    }

    // ---- a phone's voice (agent/phone_voice.py): its sound comes in and the answer goes out through Bolt, not this PC's microphone and speakers
    public void PhoneAudio(int id, string sound) { Touch(); Send(new { t = "phone_audio", id, b = sound }); }
    public void PhoneEnd(int id) => Send(new { t = "phone_end", id });
    public void PhoneCancel(int id) => Send(new { t = "phone_cancel", id });
    public async void PhoneSay(int id, string text)
    {
        Touch();
        text = SpokenText.For(text);
        string voice = VoiceId?.Invoke() ?? "";
        if (Speech.Natural(voice, NaturalVoices) is { } natural) { Send(new { t = "phone_say", id, text, voice = natural }); return; }
        var wav = await Task.Run(() => Speech.WavAsync(text, voice));
        if (wav is null) PhoneSound?.Invoke(id, 0, "", true);
        else Send(new { t = "phone_say", id, wav = Convert.ToBase64String(wav) });
    }

    /// <summary>Names speech to text should expect: artists played on this PC, and the user's saved city. Used only on this PC.</summary>
    public void Hints(string[] words) => Send(new { t = "hints", words, names = Memory.Names(), place = Memory.City().Split(',')[0].Trim() });

    /// <summary>
    /// Asks the agent's offline meaning matcher (agent/command_match.py) which known command each text means.
    /// The callback gets one canonical phrase per text ("" = not a known command), on the UI thread; it gets
    /// all "" if the agent isn't running or doesn't answer within two seconds.
    /// </summary>
    public void Match(string[] texts, Action<string[]> done)
    {
        if (!Running || texts.Length == 0) { done(texts.Select(_ => "").ToArray()); return; }
        int id = ++_matchId;
        _matchWaiting[id] = done;
        Send(new { t = "match", id, texts });
        var t = new DispatcherTimer { Interval = TimeSpan.FromSeconds(2) };
        t.Tick += (_, _) =>
        {
            t.Stop();
            if (_matchWaiting.Remove(id, out var d)) { Log.Warning("Voice: matcher didn't answer"); d(new string[texts.Length].Select(_ => "").ToArray()); }
        };
        t.Start();
    }

    public void Stop()
    {
        var p = _proc;
        _proc = null; _ready = false; WakeWord = false; _pending.Clear(); FailMatches();
        VoiceLevel.Value = 0;
        if (p is null) return;
        try { _in?.WriteLine("{\"t\":\"quit\"}"); } catch { }
        try { if (!p.WaitForExit(1500)) p.Kill(entireProcessTree: true); } catch { }
        p.Dispose();
        _log?.Dispose(); _log = null;
        Exited?.Invoke();
    }

    public void Dispose() { _idle.Stop(); Stop(); }
}
