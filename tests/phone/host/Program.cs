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
                case "quit": Log.CloseAndFlush(); return;
            }
        }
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
