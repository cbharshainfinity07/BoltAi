using System.Collections.Concurrent;
using System.Net.WebSockets;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Bolt.Shell.Core;
using Bolt.Shell.Sense;
using Serilog;

namespace Bolt.Shell.Remote;

/// <summary>One request from a phone: what Bolt does and answers goes back through this.</summary>
public sealed class PhoneTurn(long id, Action<object> send)
{
    static int _questions;
    public bool Answered { get; private set; }
    /// <summary>The yes/no question that is waiting on the phone, 0 if none. A "yes" counts only for this one.</summary>
    public int Question { get; private set; }

    public void Doing(string text) { if (!Answered && text.Length > 0) send(new { t = "doing", id, text }); }
    /// <summary>Says something out loud on the phone; only for a request that was spoken there.</summary>
    public Action<string>? Aloud { get; init; }

    public void Ask(string text, string detail)
    {
        Question = Interlocked.Increment(ref _questions);
        send(new { t = "question", q = Question, text, detail, sound = Aloud is not null });
        Aloud?.Invoke(text);
    }
    public void AskOver() { if (Question == 0) return; send(new { t = "over", q = Question }); Question = 0; }
    /// <summary>speech: how to say it, if that differs from the text. more: Bolt asked something back.</summary>
    public void Reply(string text, bool ok, string speech = "", bool more = false)
    {
        if (Answered) return;
        Answered = true;
        AskOver();
        send(new { t = "reply", id, text, ok, more, sound = Aloud is not null });
        Aloud?.Invoke(speech.Length > 0 ? speech : text);
    }
}

/// <summary>Something said into a phone, while it is heard and answered. Its sound goes to the voice agent on this PC (agent/phone_voice.py).</summary>
public sealed class PhoneSpeech(string phone, long id, int question, Action<object> send, Action<object> sendNow)
{
    static int _n;
    public static int Next() => Interlocked.Increment(ref _n);
    public string Phone => phone;
    public long Id => id;
    /// <summary>The yes/no question that was on the phone's screen, 0 if none.</summary>
    public int Question => question;
    public int N { get; } = Next();
    public bool Known { get; set; }
    public int Chars;

    public void Stop() => sendNow(new { t = "stop", id });
    public void Heard(string text, string note = "") => sendNow(new { t = "heard", id, text, note });
    public void Sound(int part, int rate, string b, bool last) => sendNow(new { t = "sound", id, part, rate, b, last });
    public PhoneTurn Turn(Action<string>? aloud) => new(id, send) { Aloud = aloud };
}

/// <summary>What Bolt does with a phone's messages (the island window).</summary>
public interface IPhoneHost
{
    void AskFromPhone(string text, PhoneTurn turn);
    void AnswerFromPhone(int question, bool yes);
    /// <summary>A piece of what is being said into the phone (base64, 8-bit mu-law, 16 kHz); null: that was all.</summary>
    void SoundFromPhone(PhoneSpeech speech, string? sound);
    /// <summary>The phone's user wants quiet: stop listening, stop talking.</summary>
    void HushFromPhone(PhoneSpeech speech);
    /// <summary>For the phone's home screen: battery, volume, what is playing. Never more than that screen shows.</summary>
    Task<PcNow> NowForPhone();
    /// <summary>A button on the phone's home screen: "volume" (0 to 1), "mute" (0 or 1), "play", "next", "back", "lock".</summary>
    void DoFromPhone(string what, double value);
    /// <summary>Settings › Phone: may phones see and control the screen? Off until switched on.</summary>
    bool ScreenAllowed { get; }
    IPcScreen ScreenForPhone();
    /// <summary>A phone sees and controls the screen from now on: this has to be visible on the PC, with a way to stop it. null: it's over.</summary>
    void ScreenInUse(string? phone, Action stop);
    /// <summary>This PC's own screen is black for whoever sits there; the phone still sees everything.</summary>
    bool Black { get; }
    /// <summary>Switches that. null when done, else why not: "locked", "nolock" or "cant".</summary>
    Task<string?> BlackForPhone(bool on);
}

/// <summary>Battery and volume are null when the PC has none; without music the title is empty.</summary>
public sealed record PcNow(int? Battery, bool Charging, double? Volume, bool Muted, string Title = "", string Artist = "", bool Playing = false);

/// <summary>
/// Phone control. Bolt calls out to the relay and waits there; nothing can connect to this PC. A phone gets in with its own key, made when
/// it was paired with the code on this screen, and with its PIN. See docs/phone.md.
/// </summary>
public sealed class PhoneLink : IDisposable
{
    static readonly TimeSpan PairFor = TimeSpan.FromMinutes(5), PinRest = TimeSpan.FromMinutes(5);

    readonly IPhoneHost _host;
    Uri? _relay;
    Room? _home, _pairing;
    readonly ConcurrentDictionary<string, DateTime> _pinOk = new();      // when each phone last showed that its owner has it
    readonly ConcurrentDictionary<string, ConcurrentQueue<(DateTime At, object Message)>> _missed = new();      // answers for a phone that was away

    public PhoneLink(IPhoneHost host) { _host = host; Phones.Changed += OnPhones; Microsoft.Win32.SystemEvents.PowerModeChanged += OnPower; }

    public string Status { get; private set; } = "Off";
    public event Action? Changed;
    void Say(string status) { if (Status == status) return; Status = status; Log.Information("Phone: {Status}", status); Changed?.Invoke(); }

    /// <summary>Bolt's own relay, for everyone who doesn't put in another one. Can only pass on what the phone and the PC have locked.</summary>
    public const string Ours = "https://go.mybolt.workers.dev";

    /// <summary>https (or http on this PC, for tests) → the relay's address, or null if it isn't one. Nothing: Bolt's own.</summary>
    public static Uri? Relay(string text) =>
        Uri.TryCreate(string.IsNullOrWhiteSpace(text) ? Ours : text.Trim(), UriKind.Absolute, out var u) && (u.Scheme == "https" || (u.Scheme == "http" && u.IsLoopback)) && u.AbsolutePath == "/" ? u : null;

    /// <summary>On, with this relay; or off (null).</summary>
    public void Use(Uri? relay)
    {
        if (relay == _relay) return;
        _relay = relay;
        _home?.Dispose(); _home = null;
        StopPairing();
        OnPhones();
    }

    // ---- the live screen: one phone at a time, and only after its PIN, every time

    PhoneScreen? _screen;
    Talk? _watcher;
    readonly object _screens = new();

    void StartScreen(Talk talk)
    {
        lock (_screens)
        {
            if (_watcher is { } other && other != talk && other.Phone?.Id != talk.Phone!.Id && other.In) { talk.Send(new { t = "screen", on = false, why = "busy" }); return; }
            EndScreen(_watcher, "");
            string name = talk.Phone!.Name;
            _watcher = talk;
            talk.Send(new { t = "screen", on = true, direct = DirectLink.Works, black = _host.Black });
            _screen = new PhoneScreen(_host.ScreenForPhone(),
                m => { if (_short?.Send(JsonSerializer.SerializeToUtf8Bytes(m)) != true) talk.SendNow(m); },
                piece => { if (_short?.Send(piece) != true) talk.SendPicture(piece); },
                why => EndScreen(talk, why)) { Stuck = DropDirect };
            Log.Information("Phone: {Name} sees and controls the screen", name);
            _host.ScreenInUse(name, () => EndScreen(talk, "stopped"));
        }
    }

    void EndScreen(Talk? talk, string why)
    {
        lock (_screens)
        {
            if (_screen is null || talk is null || _watcher != talk) return;
            Log.Information("Phone: the live screen is over {Why} ({Summary}, {Way})", why, _screen.Summary, _short is null ? "through the relay" : "direct");
            _screen.Dispose(); _screen = null; _watcher = null;
            _direct?.Dispose(); _direct = null; _short = null;
            _host.ScreenInUse(null, () => { });
        }
        if (why.Length > 0) talk.SendNow(new { t = "screen", on = false, why });
    }

    // the short way (DirectLink). It exists only while a phone controls the screen, so only after its PIN, and only the screen's messages go there.
    DirectLink? _direct;
    volatile DirectLink? _short;      // the same one, once it's open
    public bool Direct => _short is not null;

    void HeardAddress(Talk talk, JsonElement m)
    {
        if (!DirectLink.Works) return;
        DirectLink? d;
        lock (_screens)
        {
            if (_watcher != talk || _screen is null) return;
            if (m.TryGetProperty("offer", out _))
            {
                bool was = _short is not null;
                _direct?.Dispose(); _short = null;
                DirectLink? me = null;
                me = _direct = new DirectLink(talk.SendNow, x => { if (_direct == me) talk.Short(x); }, open => DirectChanged(me!, open));
                if (was) _screen.OtherWay();
            }
            d = _direct;
        }
        d?.Heard(m);
    }

    void DirectChanged(DirectLink link, bool open)
    {
        lock (_screens)
        {
            if (_direct != link || _screen is null) return;
            if (open) _short = link;
            else { bool was = _short is not null; _direct = null; _short = null; link.Dispose(); if (!was) return; Log.Information("Phone: the direct connection ended, on through the relay"); }
            _screen.OtherWay();
        }
    }

    /// <summary>The PC's own screen went black, or can be seen again: the phone's button shows it.</summary>
    public void BlackChanged(string? why = null) { Talk? t; lock (_screens) t = _watcher; t?.SendNow(new { t = "black", on = _host.Black, why }); }

    async Task Black(Talk talk, bool on)
    {
        string? why;
        try { why = await _host.BlackForPhone(on); }
        catch (Exception ex) { Log.Error(ex, "Phone: the black screen"); why = "cant"; }
        talk.SendNow(new { t = "black", on = _host.Black, why });
    }

    /// <summary>Back to the relay; false when it goes there already.</summary>
    public bool DropDirect() { if (_short is not { } d) return false; DirectChanged(d, false); return true; }

    /// <summary>Ends it from this side: Stop, or switched off in Settings.</summary>
    public void StopScreen() { Talk? t; lock (_screens) t = _watcher; EndScreen(t, "stopped"); }

    void OnPhones()
    {
        if (_relay is null) { _home?.Dispose(); _home = null; Awake(false); Say("Off"); return; }
        if (Phones.All().Count == 0) { _home?.Dispose(); _home = null; Awake(false); Say("No phone is connected yet"); return; }
        _home ??= new Room(this, _relay, Phones.RoomSecret(), null);
        Awake(true);
        Changed?.Invoke();
    }

    // ---- pairing

    public string? PairCode { get; private set; }
    public DateTime PairUntil { get; private set; }

    /// <summary>A new code for one phone, good for five minutes. The address (for the QR code) has it after #, which browsers never send.</summary>
    public string? StartPairing()
    {
        if (_relay is null || Phones.All().Count >= Phones.Max) return null;
        StopPairing();
        PairCode = PhoneCrypto.NewCode();
        PairUntil = DateTime.Now + PairFor;
        var (room, key) = PhoneCrypto.FromCode(PairCode);
        var mine = _pairing = new Room(this, _relay, room, key);
        _ = Task.Delay(PairFor).ContinueWith(_ => { if (_pairing == mine) StopPairing(); });
        Log.Information("Phone: waiting for a new phone, 5 minutes");
        Changed?.Invoke();
        return $"{_relay.GetLeftPart(UriPartial.Authority)}/#{PairCode}";
    }

    public void StopPairing()
    {
        if (_pairing is null) return;
        _pairing.Dispose(); _pairing = null; PairCode = null;
        Changed?.Invoke();
    }

    public void Remove(string id)
    {
        _home?.SendAway(id);
        _pinOk.TryRemove(id, out _);
        _missed.TryRemove(id, out _);
        Phones.Remove(id);
        Log.Information("Phone: removed");
    }

    void OnPower(object sender, Microsoft.Win32.PowerModeChangedEventArgs e) { if (e.Mode == Microsoft.Win32.PowerModes.Resume) WokeUp(); }

    /// <summary>The PC slept: the old connection is dead, though nothing says so for up to 100 seconds. A new one right away.</summary>
    public void WokeUp() { Log.Information("Phone: the PC woke up, connecting again"); _home?.Again(); _pairing?.Again(); }

    // ---- staying awake: a sleeping PC can't hear a phone

    /// <summary>Settings › Phone: keep the PC from falling asleep by itself, only while it's plugged in.</summary>
    public bool KeepAwake { get => _keepAwake; set { _keepAwake = value; Awake(_home is not null); } }
    bool _keepAwake = true;
    System.Threading.Timer? _awake;
    IntPtr _request;      // Windows' own way to ask this ("powercfg /requests" lists it with the reason); it ends with Bolt at the latest
    bool _asked;
    readonly object _power = new();

    void Awake(bool on)
    {
        lock (_power)
        {
            bool want = on && _keepAwake;
            if (want == _awake is not null) return;
            _awake?.Dispose();
            _awake = want ? new System.Threading.Timer(_ => Ask(true), null, 0, 30_000) : null;      // looks again whether it's plugged in
            if (!want) Ask(false);
        }
    }

    void Ask(bool on)
    {
        lock (_power)
        {
            on &= _awake is not null && System.Windows.Forms.SystemInformation.PowerStatus.PowerLineStatus == System.Windows.Forms.PowerLineStatus.Online;
            if (on == _asked) return;
            if (_request == IntPtr.Zero)
            {
                var why = new ReasonContext { Version = 0, Flags = 1, Reason = "Bolt: a phone may ask for something" };
                _request = PowerCreateRequest(ref why);
            }
            bool ok = on ? PowerSetRequest(_request, 1) : PowerClearRequest(_request, 1);      // 1 = the system stays awake; the screen may still turn off
            if (ok) _asked = on;
            Log.Information("Phone: {What}{Ok}", on ? "keeping the PC awake while it's plugged in" : "the PC may sleep again", ok ? "" : " (Windows said no)");
        }
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    struct ReasonContext { public uint Version, Flags; [MarshalAs(UnmanagedType.LPWStr)] public string Reason; }
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] static extern IntPtr PowerCreateRequest(ref ReasonContext why);
    [DllImport("kernel32.dll")] static extern bool PowerSetRequest(IntPtr request, int type);
    [DllImport("kernel32.dll")] static extern bool PowerClearRequest(IntPtr request, int type);

    // ---- one phone's connection

    sealed class Talk(Room room, string cid)
    {
        PhoneCrypto? _keys;
        public Phone? Phone;
        public bool In;
        int _asks; DateTime _since;
        PhoneSpeech? _speech;
        bool _tooMuch;

        public void Send(object message)
        {
            lock (this)
            {
                if (_keys is null) return;
                var (c, x) = _keys.Lock(JsonSerializer.Serialize(message));
                room.Send($"{cid}|{JsonSerializer.Serialize(new { c, x })}");
            }
        }

        /// <summary>For answers and questions: a phone drops its connection when its screen goes off, so they wait until it's back.</summary>
        void SendOrKeep(object message)
        {
            lock (this) if (_keys is not null && In) { Send(message); return; }
            // it may be back already, on a new connection
            if (room.Find(Phone!.Id) is { } now) { now.Send(message); return; }
            var kept = room.Link._missed.GetOrAdd(Phone.Id, _ => new());
            kept.Enqueue((DateTime.UtcNow, message));
            while (kept.Count > 10) kept.TryDequeue(out _);
        }

        /// <summary>For sound: worth nothing once the phone is gone.</summary>
        public void SendNow(object message) { lock (this) if (_keys is not null && In) Send(message); }

        public void SendPicture(byte[] piece)
        {
            lock (this)
            {
                if (_keys is null || !In) return;
                var (c, x) = _keys.Lock(piece);
                room.Send($"{cid}|{{\"c\":{c},\"x\":\"{x}\"}}");
            }
        }

        int _hands; DateTime _handsSince;
        bool TooManyHands()
        {
            if (DateTime.UtcNow - _handsSince > TimeSpan.FromSeconds(10)) { _handsSince = DateTime.UtcNow; _hands = 0; }
            return ++_hands > 900;
        }

        /// <summary>Checks and counts. Five wrong ones in a row remove the phone, whatever they were for.</summary>
        bool PinRight(JsonElement m, Phone phone, bool watch)
        {
            if (PhoneCrypto.PinIs(Text(m, "pin", 8), phone.PinSalt, phone.PinHash))
            {
                if (phone.Wrong > 0) Phones.Put(phone with { Wrong = 0 });
                return true;
            }
            int wrong = phone.Wrong + 1;
            Log.Warning("Phone: wrong PIN from {Name}, {N} of {Max}", phone.Name, wrong, Phones.MaxWrong);
            if (wrong >= Phones.MaxWrong) { room.Link.Remove(phone.Id); return false; }
            Phones.Put(phone with { Wrong = wrong });
            Send(new { t = "pin?", left = Phones.MaxWrong - wrong, watch });
            return false;
        }

        bool TooMany()
        {
            if (DateTime.UtcNow - _since > TimeSpan.FromMinutes(1)) { _since = DateTime.UtcNow; _asks = 0; }
            return ++_asks > 20;
        }
        int _taps; DateTime _tapsSince;
        /// <summary>For the home screen's buttons; a finger on the volume sends several a second.</summary>
        bool TooManyTaps()
        {
            if (DateTime.UtcNow - _tapsSince > TimeSpan.FromMinutes(1)) { _tapsSince = DateTime.UtcNow; _taps = 0; }
            return ++_taps > 400;
        }

        async Task Now()
        {
            try
            {
                var n = await room.Link._host.NowForPhone();
                SendNow(new { t = "pc", battery = n.Battery, charging = n.Charging, volume = n.Volume, muted = n.Muted, title = Cut(n.Title), artist = Cut(n.Artist), playing = n.Playing, locked = LockedPc.Now, screen = room.Link._host.ScreenAllowed });
            }
            catch (Exception ex) { Log.Warning(ex, "Phone: couldn't say how the PC is"); }
        }
        static string Cut(string s) => s.Length > 200 ? s[..200] : s;

        const string Slowly = "That's a lot at once. Wait a minute, then ask again.";

        public void Gone() { room.Link.EndScreen(this, ""); lock (this) { _keys?.Dispose(); _keys = null; In = false; } }

        public void Close() { room.Link.EndScreen(this, ""); lock (this) { _keys?.Dispose(); _keys = null; In = false; } room.Send(cid + "|"); }

        public void Got(string text)
        {
            using var doc = JsonDocument.Parse(text);
            var m = doc.RootElement;
            if (m.TryGetProperty("t", out var t) && t.GetString() == "hi") { Hello(m); return; }
            string plain;
            lock (this) { if (_keys is null) return; plain = _keys.Open(m.GetProperty("c").GetUInt32(), m.GetProperty("x").GetString()!); }
            using var inner = JsonDocument.Parse(plain);
            if (room.PairKey is not null) Pair(inner.RootElement); else Message(inner.RootElement);
        }

        void Hello(JsonElement m)
        {
            string device = m.GetProperty("d").GetString() ?? "";
            byte[]? key = room.PairKey is { } pair && device == "pair" ? pair
                : room.PairKey is null && (Phone = Phones.Find(device)) is { } p ? Convert.FromBase64String(p.Key) : null;
            if (key is null) { Log.Information("Phone: an unknown phone tried to connect"); room.Send(cid + "|"); return; }
            room.Link.EndScreen(this, "");
            In = false;
            var (keys, e, n) = PhoneCrypto.Agree(device, key, m.GetProperty("e").GetString()!, m.GetProperty("n").GetString()!);
            lock (this)
            {
                _keys?.Dispose();
                _keys = keys;
                room.Send($"{cid}|{JsonSerializer.Serialize(new { t = "hi", e, n })}");      // before anything locked with the new keys
            }
        }

        void Pair(JsonElement m)
        {
            string pin = Text(m, "pin", 8), name = Regex.Replace(Text(m, "name", 30), @"[^\w .'-]", "").Trim();
            if (Text(m, "t", 10) != "pair" || !Regex.IsMatch(pin, @"^\d{4,8}$")) { Close(); return; }
            var (salt, hash) = PhoneCrypto.HashPin(pin);
            byte[] key = RandomNumberGenerator.GetBytes(32);
            var phone = new Phone(Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(8)), name.Length > 0 ? name : "Phone", Convert.ToBase64String(key), salt, hash, DateTime.Now);
            var link = room.Link;
            Phones.Put(phone);
            link._pinOk[phone.Id] = DateTime.UtcNow;      // the PIN was chosen a second ago
            Log.Information("Phone: {Name} is connected now", phone.Name);
            Send(new { t = "paired", id = phone.Id, key = phone.Key, room = PhoneCrypto.RoomName(Phones.RoomSecret()), pc = Environment.MachineName });
            _ = Task.Delay(1500).ContinueWith(_ => { if (link._pairing == room) link.StopPairing(); });     // one code, one phone
            room.Used = true;
        }

        /// <summary>What came the short way: nothing but the screen's own messages is taken from there.</summary>
        public void Short(JsonElement m) { if (In && Phone is { } phone) Screen(Text(m, "t", 10), m, phone); }

        /// <summary>The touchpad, the keyboard, and which pictures arrived. True: it was one of these.</summary>
        bool Screen(string t, JsonElement m, Phone phone)
        {
            if (t is not ("got" or "hand" or "view")) return false;
            var link = room.Link;
            if (link._watcher != this || link._screen is not { } screen) return true;
            if (t == "got") { if (m.TryGetProperty("n", out var gn) && gn.TryGetInt32(out int drawn)) screen.Got(drawn); return true; }      // the page says this by itself, so it's no sign of the owner
            link._pinOk[phone.Id] = DateTime.UtcNow;
            if (t == "view") screen.View(m.TryGetProperty("sharp", out var sharp) && sharp.ValueKind == JsonValueKind.True);
            else if (!TooManyHands() && m.TryGetProperty("e", out var events)) screen.Hand(events);
            return true;
        }

        void Message(JsonElement m)
        {
            var link = room.Link;
            if (Phones.Find(Phone!.Id) is not { } phone) { Send(new { t = "removed" }); Close(); return; }
            Phone = phone;
            string t = Text(m, "t", 10);
            switch (t)
            {
                case "in" when link._pinOk.TryGetValue(phone.Id, out var at) && DateTime.UtcNow - at < PinRest:
                    Enter();
                    return;
                case "in":
                    Send(new { t = "pin?", left = Phones.MaxWrong - phone.Wrong });
                    return;
                case "pin":
                    if (PinRight(m, phone, false)) Enter();
                    return;
                case "bye":
                    link.Remove(phone.Id);
                    return;
            }
            if (!In) { Send(new { t = "pin?", left = Phones.MaxWrong - phone.Wrong }); return; }
            if (t == "pc")      // the home screen looks by itself now and then: that is no sign that the phone's owner is there, so it doesn't put off the PIN
            {
                if (!TooManyTaps()) _ = Now();
                return;
            }
            switch (t)
            {
                case "watch" when !link._host.ScreenAllowed:
                    Send(new { t = "screen", on = false, why = "off" });
                    return;
                case "watch":
                    if (PinRight(m, phone, true)) { link._pinOk[phone.Id] = DateTime.UtcNow; link.StartScreen(this); }
                    return;
                case "unwatch":
                    link.EndScreen(this, "");
                    return;
                case "rtc":
                    link.HeardAddress(this, m);
                    return;
                case "black":      // only from the phone that has just shown its PIN and sees the screen
                    if (link._watcher == this && !TooManyTaps() && m.TryGetProperty("on", out var black) && black.ValueKind is JsonValueKind.True or JsonValueKind.False)
                    {
                        link._pinOk[phone.Id] = DateTime.UtcNow;
                        bool off = black.ValueKind == JsonValueKind.True;
                        _ = Task.Run(() => link.Black(this, off));
                    }
                    return;
            }
            if (Screen(t, m, phone)) return;
            link._pinOk[phone.Id] = DateTime.UtcNow;
            switch (t)
            {
                case "do":
                    double value = m.TryGetProperty("v", out var dv) && dv.ValueKind == JsonValueKind.Number ? Math.Clamp(dv.GetDouble(), 0, 1) : 0;
                    if (Text(m, "what", 10) is "volume" or "mute" or "play" or "next" or "back" or "lock" && !TooManyTaps()) link._host.DoFromPhone(Text(m, "what", 10), value);
                    return;
                case "ask":
                    long id = m.TryGetProperty("id", out var i) && i.TryGetInt64(out long v) ? v : 0;
                    var turn = new PhoneTurn(id, SendOrKeep);
                    if (TooMany()) { turn.Reply(Slowly, false); return; }
                    string text = Text(m, "text", 500).Trim();
                    if (text.Length > 0) link._host.AskFromPhone(text, turn);
                    return;
                case "answer":
                    link._host.AnswerFromPhone(m.GetProperty("q").GetInt32(), m.GetProperty("yes").GetBoolean());
                    return;
                case "talk":      // a quarter of a second of sound
                    long said = m.GetProperty("id").GetInt64();
                    if (_speech?.Id != said)
                    {
                        if (_speech is not null) link._host.HushFromPhone(_speech);
                        _speech = new PhoneSpeech(phone.Id, said, m.TryGetProperty("q", out var q) ? q.GetInt32() : 0, SendOrKeep, SendNow);
                        if (_tooMuch = TooMany()) _speech.Turn(null).Reply(Slowly, false);
                    }
                    string sound = Text(m, "b", 12000);
                    if (_tooMuch || (_speech.Chars += sound.Length) > 480_000) return;      // about 22 seconds; the voice agent stops after 14
                    link._host.SoundFromPhone(_speech, sound);
                    return;
                case "end" when _speech is not null && !_tooMuch:
                    link._host.SoundFromPhone(_speech, null);
                    return;
                case "hush" when _speech is not null:
                    link._host.HushFromPhone(_speech);
                    return;
            }
        }

        void Enter()
        {
            In = true;
            room.Link._pinOk[Phone!.Id] = DateTime.UtcNow;
            Send(new { t = "in", locked = LockedPc.Now });
            if (room.Link._missed.TryRemove(Phone.Id, out var kept))
                foreach (var (at, message) in kept) if (DateTime.UtcNow - at < TimeSpan.FromHours(12)) Send(message);
            Log.Information("Phone: {Name} is in", Phone.Name);
        }

        static string Text(JsonElement m, string name, int max) =>
            m.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String && v.GetString() is { } s ? s.Length > max ? s[..max] : s : "";
    }

    // ---- a room at the relay: the PC's own, or the one for pairing

    sealed class Room : IDisposable
    {
        public readonly PhoneLink Link;
        public readonly byte[]? PairKey;
        public bool Used;
        readonly CancellationTokenSource _stop = new();
        readonly System.Threading.Channels.Channel<string> _out = System.Threading.Channels.Channel.CreateUnbounded<string>();
        readonly ConcurrentDictionary<string, Talk> _talks = new();
        int _bad;

        public Room(PhoneLink link, Uri relay, string secret, byte[]? pairKey)
        {
            Link = link; PairKey = pairKey;
            var ws = new UriBuilder(relay) { Scheme = relay.Scheme == "https" ? "wss" : "ws", Path = "/ws", Query = $"room={PhoneCrypto.RoomName(secret)}&side=pc" }.Uri;
            _ = Task.Run(() => Stay(ws, secret));
        }

        CancellationTokenSource? _now;      // this connection, or the wait for the next one
        volatile bool _again;
        public void Again() { _again = true; try { _now?.Cancel(); } catch (ObjectDisposedException) { } }

        public void Send(string text) => _out.Writer.TryWrite(text);

        public Talk? Find(string phone) => _talks.Values.FirstOrDefault(t => t.In && t.Phone?.Id == phone);

        /// <summary>Tells a phone it was removed. It can do nothing from now on; the line closes a moment later, or the message gets lost with it.</summary>
        public void SendAway(string phone)
        {
            foreach (var t in _talks.Values.Where(t => t.Phone?.Id == phone).ToArray())
            {
                Link.EndScreen(t, "");
                t.In = false;
                t.Send(new { t = "removed" });
                _ = Task.Delay(300).ContinueWith(_ => t.Close());
            }
        }

        async Task Stay(Uri ws, string secret)
        {
            int wait = 1;
            while (!_stop.IsCancellationRequested)
            {
                using var now = _now = CancellationTokenSource.CreateLinkedTokenSource(_stop.Token);
                _again = false;
                try
                {
                    using var s = new ClientWebSocket();
                    s.Options.SetRequestHeader("X-Bolt-Room", secret);
                    s.Options.KeepAliveInterval = TimeSpan.Zero;      // "ping" below keeps it open; the relay answers that without cost
                    using (var soon = CancellationTokenSource.CreateLinkedTokenSource(now.Token)) { soon.CancelAfter(15000); await s.ConnectAsync(ws, soon.Token); }
                    wait = 1;
                    if (PairKey is null) Link.Say("Ready for your phone");
                    using var over = CancellationTokenSource.CreateLinkedTokenSource(now.Token);
                    var sending = Sending(s, over.Token);
                    try { await Reading(s, over); }
                    finally { over.Cancel(); await sending; }
                    if ((int?)s.CloseStatus == 4001) { Link.Say("Another PC is using this connection"); wait = 60; }
                }
                catch (Exception ex)
                {
                    if (_stop.IsCancellationRequested) return;
                    if (ex is not (WebSocketException or OperationCanceledException or System.Net.Http.HttpRequestException or System.IO.IOException)) Log.Error(ex, "Phone: the connection stopped");
                    if (PairKey is null) Link.Say("Can't reach the relay; trying again");
                    Log.Information("Phone: relay {Why}, again in {Wait} s", ex.GetType().Name, wait);
                }
                foreach (var t in _talks.Values) t.Gone();
                _talks.Clear();
                try { await Task.Delay(TimeSpan.FromSeconds(wait), now.Token); } catch (OperationCanceledException) { if (_stop.IsCancellationRequested) return; }
                wait = _again ? 1 : Math.Min(60, wait * 2);
            }
        }

        async Task Sending(ClientWebSocket s, CancellationToken stop)
        {
            try
            {
                while (true)
                {
                    using var nap = CancellationTokenSource.CreateLinkedTokenSource(stop);
                    nap.CancelAfter(40000);
                    string text;
                    try { text = await _out.Reader.ReadAsync(nap.Token); }
                    catch (OperationCanceledException) when (!stop.IsCancellationRequested) { text = "ping"; }
                    await s.SendAsync(Encoding.UTF8.GetBytes(text), WebSocketMessageType.Text, true, stop);
                }
            }
            catch (Exception ex) when (ex is OperationCanceledException or WebSocketException or ObjectDisposedException) { }
        }

        async Task Reading(ClientWebSocket s, CancellationTokenSource over)
        {
            var buffer = new byte[64 * 1024];
            while (true)
            {
                int n = 0;
                WebSocketReceiveResult r;
                over.CancelAfter(TimeSpan.FromSeconds(100));      // no "pong" for that long: the line is dead (the PC slept, the Wi-Fi changed)
                do
                {
                    r = await s.ReceiveAsync(new ArraySegment<byte>(buffer, n, buffer.Length - n), over.Token);
                    n += r.Count;
                    if (n == buffer.Length) return;
                } while (!r.EndOfMessage);
                if (r.MessageType != WebSocketMessageType.Text) return;
                string text = Encoding.UTF8.GetString(buffer, 0, n);
                if (text.Length < 13 || text[12] != '|') continue;
                string cid = text[..12];
                if (text.Length == 13) { if (_talks.TryRemove(cid, out var left)) left.Gone(); continue; }
                if (Used) continue;
                var talk = _talks.GetOrAdd(cid, c => new Talk(this, c));
                try { talk.Got(text[13..]); }
                catch (Exception ex) when (ex is CryptographicException or JsonException or FormatException or KeyNotFoundException or InvalidOperationException)
                {
                    Log.Warning("Phone: a message that isn't right ({Why}), closing that connection", ex.GetType().Name);
                    talk.Close();
                    _talks.TryRemove(cid, out _);
                    if (PairKey is not null && ++_bad >= 5) { Log.Warning("Phone: five wrong tries, the code is cancelled"); Link.StopPairing(); return; }
                }
            }
        }

        public void Dispose() { foreach (var t in _talks.Values) Link.EndScreen(t, "stopped"); _stop.CancelAfter(1000); _talks.Clear(); }      // a last message ("removed") may still be on its way
    }

    public void Dispose() { Microsoft.Win32.SystemEvents.PowerModeChanged -= OnPower; Phones.Changed -= OnPhones; _home?.Dispose(); _pairing?.Dispose(); Awake(false); }
}
