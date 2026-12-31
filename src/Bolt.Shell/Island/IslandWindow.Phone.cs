using System.Windows.Threading;
using Bolt.Shell.Core;
using Bolt.Shell.Remote;
using Bolt.Shell.Sense;
using Bolt.Shell.Tools;
using Serilog;

namespace Bolt.Shell.Island;

/// <summary>
/// A request from a paired phone runs like a spoken one, and the island shows it, but the microphone stays out of it: the answer and the
/// yes/no questions go to the phone, and nothing is said out loud. The phone showed its key and PIN, so a locked PC doesn't stop it.
/// </summary>
public partial class IslandWindow : IPhoneHost
{
    PhoneTurn? _phone;      // the request that is running now came from a phone

    public void AskFromPhone(string text, PhoneTurn turn) => _ui.BeginInvoke(() => FromPhone(text, turn, 0));

    void FromPhone(string text, PhoneTurn turn, int tries)
    {
        if (_ai && _content.Id is IslandStateId.AiDone or IslandStateId.AiFailed or IslandStateId.AiCancelled) EndVoice();     // the last one is only still showing
        if (_ai && _phone is { Answered: true } && _followUp)       // the reply to what Bolt asked back
        {
            _phone = turn;
            _aiEnd?.Stop();
            Log.Information("Phone: {Text}", Messages.ForLog(text));
            OnHeard(text, 0);
            return;
        }
        if (_ai)
        {
            if (tries >= 20) { turn.Reply("Bolt is busy with something else. Try again in a moment.", false); return; }
            var later = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
            later.Tick += (_, _) => { later.Stop(); FromPhone(text, turn, tries + 1); };
            later.Start();
            return;
        }
        BeginSession();
        _phone = turn;
        Log.Information("Phone: {Text}", Messages.ForLog(text));
        ShowAi(IslandStateId.AiUnderstanding, "From your phone");
        OnHeard(text, 0);
    }

    public void AnswerFromPhone(int question, bool yes) => _ui.BeginInvoke(() =>
    {
        if (_ask is not { } waiting || _phone is null || _phone.Question != question) return;       // too late, or for another question
        Log.Information("Phone: answered {Answer}", yes ? "yes" : "no");
        _ask = null;
        _phone.AskOver();
        if (yes) ShowAi(IslandStateId.AiExecuting, "Working…");
        waiting.TrySetResult(yes);
    });

    // ---- the phone's home screen

    public async Task<PcNow> NowForPhone()
    {
        var sound = await VolumeControl.GetAsync();
        var media = await _ui.InvokeAsync(() => _media);
        var power = System.Windows.Forms.SystemInformation.PowerStatus;
        bool battery = !power.BatteryChargeStatus.HasFlag(System.Windows.Forms.BatteryChargeStatus.NoSystemBattery) && power.BatteryLifePercent <= 1;
        return new(battery ? (int)Math.Round(power.BatteryLifePercent * 100) : null, power.PowerLineStatus == System.Windows.Forms.PowerLineStatus.Online,
            sound?.Level, sound?.Muted == true, media?.Title ?? "", media?.Artist ?? "", media?.Playing == true);
    }

    public void DoFromPhone(string what, double value)
    {
        if (what != "volume") Log.Information("Phone: {What}", what);
        switch (what)
        {
            case "volume": VolumeControl.Set((float)value, value > 0 ? false : null); break;
            case "mute": VolumeControl.SetMute(value > 0.5); break;
            case "lock": ChangeTools.LockSoon(); break;
            default:
                _ui.BeginInvoke(() =>
                {
                    if (_media is { } m && (what == "play" ? m.CanPlayPause : what == "next" ? m.CanNext : m.CanPrev))
                        MediaRequested?.Invoke(what == "play" ? MediaAction.PlayPause : what == "next" ? MediaAction.Next : MediaAction.Previous, 0);
                });
                break;
        }
    }

    // ---- the live screen

    /// <summary>The phone that sees and controls this PC now. The notch carries a red dot then; when it's out of sight, the edge of the screen does.</summary>
    string? _phoneHere;
    Action? _phoneStop;
    UI.PhoneDot? _phoneDot;

    public bool ScreenAllowed => _settings.Current.PhoneScreen;
    public IPcScreen ScreenForPhone() => new PcScreen();
    public void ScreenInUse(string? phone, Action stop) => _ui.BeginInvoke(() =>
    {
        _phoneDot?.Close(); _phoneDot = null;
        (_phoneHere, _phoneStop) = (phone, stop);
        if (phone is not null && !_ai && _ringing is null) ShowPhone(false);
        else if (_content.Id == IslandStateId.PhoneControl) ShowRest();
        else Push();
    });

    public bool Black => BlackScreen.On;
    readonly object _lights = new();
    bool _quiet;      // the sound was on before the screen went black
    int? _bright;     // and how bright it was: a black screen still glows in a dark room

    public async Task<string?> BlackForPhone(bool on)
    {
        bool was = BlackScreen.On, sound = on && !was && await VolumeControl.GetAsync() is { Muted: false };
        if (BlackScreen.Turn(on) is { } why) { Log.Information("Phone: the PC's screen stays as it is ({Why})", why); return why; }
        if (sound) { _quiet = true; VolumeControl.SetMute(true); }
        if (on && !was) _ = Task.Run(() =>
        {
            lock (_lights) if (BlackScreen.On && SystemTools.SetBrightness.Current() is > 0 and var level && SystemTools.SetBrightness.Write(0)) _bright = level;
        });
        return null;
    }

    /// <summary>It went black or it's over, also because somebody touched the PC and it locked.</summary>
    public void BlackChanged()
    {
        if (BlackScreen.On) return;
        Task.Run(() => { lock (_lights) if (!BlackScreen.On && _bright is { } level) { _bright = null; SystemTools.SetBrightness.Write(level); } });
        if (!_quiet) return;
        _quiet = false;
        VolumeControl.SetMute(false);
    }

    /// <summary>Whoever speaks to this PC may be anybody: it's locked, or it's black and its owner is somewhere else with the phone.</summary>
    static bool Strangers => LockedPc.Now || BlackScreen.On;

    /// <summary>Who it is, with Stop: for a moment when it starts, and after a click on the red dot.</summary>
    void ShowPhone(bool clicked)
    {
        if (_phoneHere is not { } name) return;
        _clockTimer.Stop(); _collapseTimer.Stop(); _activityTimer.Stop();
        _mediaExpanded = false;
        _content = IslandContent.Card(IslandStateId.PhoneControl, name, "Sees and controls this PC");
        _eventTs = System.Diagnostics.Stopwatch.GetTimestamp();
        _expireOnLeave = clicked;      // stays until the pointer leaves
        Push(); StateChanged?.Invoke(_content.Id);
        if (!clicked) { _activityTimer.Interval = TimeSpan.FromSeconds(4); _activityTimer.Start(); }
    }

    void ClickPhone(float x, float y)
    {
        var (bx, by, bw, bh) = CardBox(_content.ExpandedH);
        if (Hit(UtilRects.FileCard(bx, by, bw, bh).Chip, x, y, 6)) _phoneStop?.Invoke();
        ShowRest();
    }

    /// <summary>The dot at the edge of the screen, only while the notch is out of sight.</summary>
    void PlaceDot()
    {
        bool want = _phoneHere is not null && (_away || _fullscreenHidden);
        if (want && _phoneDot is null) (_phoneDot = new UI.PhoneDot(_phoneHere!, () => _phoneStop?.Invoke())).Show();
        else if (!want && _phoneDot is { } dot) { _phoneDot = null; dot.Close(); }
    }

    // ---- talking to the phone: this PC writes down what was said there, and the answer is spoken there

    readonly Dictionary<int, PhoneSpeech> _speaking = [];      // by number at the voice agent: a phone that is talking (its own N), or being talked to (another)

    public void SoundFromPhone(PhoneSpeech speech, string? sound) => _ui.BeginInvoke(() =>
    {
        if (!speech.Known)
        {
            speech.Known = true;
            string? why = !_settings.Current.Voice ? "Bolt's voice is switched off on the PC. You can type instead."
                : VoiceAgent.Problem() is { } missing ? missing + ". You can type instead."
                : Agent().Start() ? null : "Bolt's voice couldn't start on the PC. You can type instead.";
            if (why is not null) { speech.Heard(""); speech.Turn(null).Reply(why, false); return; }
            _speaking[speech.N] = speech;
        }
        if (!_speaking.ContainsKey(speech.N)) return;      // already written down, or cancelled
        if (sound is null) Agent().PhoneEnd(speech.N); else Agent().PhoneAudio(speech.N, sound);
    });

    public void HushFromPhone(PhoneSpeech speech) => _ui.BeginInvoke(() => Hush(speech.Phone, true));

    void Hush(string phone, bool listening)
    {
        foreach (var (n, s) in _speaking.Where(p => p.Value.Phone == phone && (listening || p.Key != p.Value.N)).ToArray())
        {
            _speaking.Remove(n);
            _agent?.PhoneCancel(n);
        }
    }

    void SayOnPhone(PhoneSpeech speech, string text)
    {
        Hush(speech.Phone, false);      // "Delete X?" doesn't go on under the answer
        int n = PhoneSpeech.Next();
        _speaking[n] = speech;
        Agent().PhoneSay(n, text);
    }

    void ListenToPhones(VoiceAgent a)
    {
        a.PhoneStop += n => _speaking.GetValueOrDefault(n)?.Stop();
        a.PhoneSound += (n, rate, b, last) =>
        {
            if (!_speaking.TryGetValue(n, out var s)) return;
            s.Sound(n, rate, b, last);
            if (last) _speaking.Remove(n);
        };
        a.PhoneHeard += (n, text, ms) =>
        {
            if (!_speaking.Remove(n, out var s)) return;
            Log.Information("Phone: heard {Text} (speech to text {Ms} ms)", Messages.ForLog(text), ms);
            if (text.Trim().Length == 0) { s.Heard("", "I didn't catch that. Tap the microphone and try again."); return; }
            if (s.Question > 0)      // said while a yes/no question was on the phone's screen: it can only be the answer to that one
            {
                string said = VoiceCommands.Normalise(text);
                bool no = No.IsMatch(said), yes = !no && Yes.IsMatch(said), open = _ask is not null && _phone?.Question == s.Question;
                s.Heard(text, !open ? "That question is already over." : yes || no ? "" : "Say yes or no, or tap one.");
                if (open && (yes || no)) AnswerFromPhone(s.Question, yes);
                return;
            }
            s.Heard(text);
            FromPhone(text, s.Turn(t => SayOnPhone(s, t)), 0);
        };
        a.Exited += () =>
        {
            foreach (var (n, s) in _speaking) if (n == s.N) s.Heard("", "Bolt's voice stopped on the PC. Try again.");
            _speaking.Clear();
        };
    }

    /// <summary>The whole answer in words: the island's two lines, or what would have been said if that is more.</summary>
    static string ForPhone(string title, string detail, string speech) =>
        speech.Length > title.Length + detail.Length + 2 ? speech : detail.Length > 0 ? $"{title}\n{detail}" : title;
}
