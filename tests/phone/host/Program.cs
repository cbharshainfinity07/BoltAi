// host <relay> <data folder>: commands on stdin, one line of JSON back for each.
using System.Text.Json;
using Bolt.Shell.Core;
using Bolt.Shell.Remote;
using Serilog;

namespace Bolt.Shell.Core
{
    static class SettingsStore { public static string DataDir = ""; }
}

static class Program
{
    static void Say(object o) { lock (Console.Out) { Console.Out.WriteLine(JsonSerializer.Serialize(o)); Console.Out.Flush(); } }

    static string Copy(string f) { var t = f + ".copy"; File.Copy(f, t, true); return t; }

    static void Main(string[] args)
    {
        if (args[0] == "qr")
        {
            foreach (var text in args[1..])
            {
                var q = QrCode.Make(text)!;
                int n = q.GetLength(0);
                Say(new { text, rows = Enumerable.Range(0, n).Select(r => string.Concat(Enumerable.Range(0, n).Select(c => q[r, c] ? '1' : '0'))) });
            }
            return;
        }
        Directory.CreateDirectory(SettingsStore.DataDir = args[1]);
        Log.Logger = new LoggerConfiguration().WriteTo.File(Path.Combine(args[1], "host.log")).CreateLogger();
        var bolt = new PretendBolt();
        using var link = new PhoneLink(bolt) { KeepAwake = false };
        link.Use(PhoneLink.Relay(args[0]));
        Say(new { ready = true });
        while (Console.In.ReadLine() is { } line)
        {
            switch (line.Split(' ')[0])
            {
                case "pair": Say(new { address = link.StartPairing(), code = link.PairCode }); break;
                case "status": Say(new { link.Status, code = link.PairCode, phones = Phones.All().Count, wrong = Phones.All().Select(p => p.Wrong), bolt.Asked }); break;
                case "awake": link.KeepAwake = line.EndsWith("on"); Thread.Sleep(300); Say(new { log = File.ReadAllLines(Directory.GetFiles(args[1], "*.log")[0] is var f ? Copy(f) : "").Where(l => l.Contains("awake") || l.Contains("sleep again")) }); break;
                case "remove": link.Remove(Phones.All()[0].Id); Say(new { ok = true }); break;
                case "screen": bolt.ScreenAllowed = line.EndsWith("on"); if (!bolt.ScreenAllowed) link.StopScreen(); Say(new { ok = true }); break;
                case "stop": bolt.Stop?.Invoke(); Say(new { ok = true }); break;
                case "idle": PhoneScreen.Idle = TimeSpan.FromMilliseconds(int.Parse(line.Split(' ')[1])); Say(new { ok = true }); break;
                case "paint": bolt.Screen.Paint(line.Split(' ')[1]); Say(new { ok = true }); break;
                case "hands": Say(new { bolt.Screen.Did, bolt.Watching, link.Direct, bolt.Black }); break;
                case "black": bolt.BlackWhy = line.Split(' ')[1] is "ok" or "over" ? null : line.Split(' ')[1]; if (line.EndsWith("over")) { bolt.Black = false; link.BlackChanged(); } Say(new { ok = true }); break;
                case "relay": Say(new { to = PhoneLink.Relay(line[5..])?.Authority }); break;
                case "wake": link.WokeUp(); Say(new { ok = true }); break;
                case "cut": Say(new { ok = link.DropDirect() }); break;
                case "quit": Log.CloseAndFlush(); return;
            }
        }
    }

    /// <summary>A screen of 1600 x 900 with a white window on blue; "paint red" draws a small red square in it, "paint dark" locks it.</summary>
    sealed class PretendScreen : IPcScreen
    {
        public List<string> Did { get; } = [];
        string _paint = "";
        (double X, double Y) _at = (0.5, 0.5);
        public void Paint(string what) => _paint = what;

        public Picture? Look(int width)
        {
            if (_paint == "dark") return null;
            int w = Math.Min(width, 1600), h = w * 900 / 1600;
            var px = new byte[w * h * 4];
            for (int y = 0; y < h; y++) for (int x = 0; x < w; x++)
            {
                double u = (double)x / w, v = (double)y / h;
                var (b, g, r) = _paint == "red" && u is > .5 and < .52 && v is > .5 and < .54 ? (0, 0, 255) : u is > .2 and < .8 && v is > .15 and < .8 ? (250, 250, 250) : (170 + (int)(60 * v), 90, 40);
                int at = (y * w + x) * 4;
                (px[at], px[at + 1], px[at + 2]) = ((byte)b, (byte)g, (byte)r);
            }
            return new(w, h, px);
        }
        void Add(FormattableString what) { lock (Did) Did.Add(FormattableString.Invariant(what)); }
        public (double X, double Y) Cursor() => _at;
        public void Move(double x, double y) { _at = (x, y); Add($"move {x:0.00} {y:0.00}"); }
        public void Button(bool right, bool down) => Add($"{(right ? "right" : "left")} {(down ? "down" : "up")}");
        public void Wheel(double n) => Add($"wheel {n:0.0}");
        public void Key(string keys) => Add($"key {keys}");
        public void Type(string text) => Add($"type {text}");
        public void Dispose() { }
    }

    sealed class PretendBolt : IPhoneHost
    {
        public List<string> Asked { get; } = [];
        PhoneTurn? _turn;
        TaskCompletionSource<bool>? _ask;

        public async void AskFromPhone(string text, PhoneTurn turn)
        {
            Asked.Add(text);
            _turn = turn;
            turn.Doing("Working…");
            if (text.StartsWith("delete"))
            {
                _ask = new();
                turn.Ask("Delete “test.txt”?", "It goes to the Recycle Bin");
                turn.Reply(await _ask.Task ? "Deleted" : "OK, I left it alone.", true);
                return;
            }
            if (text.StartsWith("slow")) await Task.Delay(1500);
            turn.Reply("You said: " + text, true);
        }

        public void AnswerFromPhone(int question, bool yes) { if (_turn?.Question == question) _ask?.TrySetResult(yes); }

        readonly List<byte> _sound = [];
        PhoneSpeech? _speech;
        public void SoundFromPhone(PhoneSpeech speech, string? sound)
        {
            if (_speech != speech) { _speech = speech; _sound.Clear(); }
            if (sound is not null) { _sound.AddRange(Convert.FromBase64String(sound)); return; }
            speech.Stop();
            string words = $"{_sound.Count} bytes {Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(_sound.ToArray()))[..12]}";
            speech.Heard(words);
            AskFromPhone(words, speech.Turn(_ =>
            {
                for (int i = 0; i < 6; i++) speech.Sound(1, 16000, Convert.ToBase64String(Enumerable.Repeat((byte)i, 16000).ToArray()), i == 5);
            }));
        }
        public void HushFromPhone(PhoneSpeech speech) { Asked.Add("hush"); }

        public bool ScreenAllowed { get; set; } = true;
        public string? Watching { get; private set; }
        public Action? Stop { get; private set; }
        public PretendScreen Screen { get; } = new();
        public IPcScreen ScreenForPhone() => Screen;
        public void ScreenInUse(string? phone, Action stop) { Watching = phone; Stop = stop; }
        public bool Black { get; set; }
        public string? BlackWhy { get; set; }
        public Task<string?> BlackForPhone(bool on) { if (BlackWhy is null) Black = on; return Task.FromResult(BlackWhy); }

        PcNow _now = new(64, false, 0.42, false, "Morning mix", "Test artist", true);
        public Task<PcNow> NowForPhone() => Task.FromResult(_now);
        public void DoFromPhone(string what, double value)
        {
            Asked.Add($"do {what} {value.ToString(System.Globalization.CultureInfo.InvariantCulture)}");
            _now = what switch { "volume" => _now with { Volume = value, Muted = false }, "mute" => _now with { Muted = value > 0.5 }, "play" => _now with { Playing = !_now.Playing },
                "next" => _now with { Title = "Next song" }, _ => _now };
        }
    }
}
