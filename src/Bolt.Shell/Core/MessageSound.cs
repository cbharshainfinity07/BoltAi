using System.IO;
using System.Media;
using System.Text.RegularExpressions;
using System.Windows.Media;
using System.Windows.Threading;
using Serilog;

namespace Bolt.Shell.Core;

/// <summary>
/// The sound of a new message: a short, soft two-note chime of Bolt's own, or a sound file the user picked (a phone's own message sound belongs to
/// its maker, so it can't come with Bolt, but anybody can choose a file they have). Only for apps people write in, not while Bolt listens or
/// speaks, and once for several messages that come together.
/// </summary>
public static class MessageSound
{
    static readonly Regex Apps = new(@"\b(whatsapp|messages?|messenger|telegram|signal|instagram|discord|slack|teams|skype|viber|wechat|line|imessage|phone link|google chat|snapchat|zoom|arattai|sms)\b",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    /// <summary>Set by the island: true while Bolt listens, thinks or speaks.</summary>
    public static Func<bool>? Busy;
    static long _last = -10_000;
    static SoundPlayer? _chime;            // kept, or the sound is collected while it plays
    static MediaPlayer? _own;

    public static bool IsMessage(string app) => Apps.IsMatch(app);

    /// <summary>Whether this notification gets the sound now.</summary>
    public static bool Wanted(string app, bool on, bool busy, long now, long last) => on && !busy && IsMessage(app) && now - last >= 2500;

    public static void Arrived(string app, BoltSettings s)
    {
        long now = Environment.TickCount64;
        // a test message is sent as PowerShell (tests/voice/toast.ps1)
        if (!Wanted(app == "Windows PowerShell" && SettingsStore.Testing ? "SMS" : app, s.MessageSound, Busy?.Invoke() ?? false, now, _last)) return;
        _last = now;
        Log.Information("Message sound for {App}", app);
        Play(s.MessageSoundFile);
    }

    public static void Play(string file = "")
    {
        if (System.Windows.Application.Current?.Dispatcher is { } ui && !ui.CheckAccess()) { ui.BeginInvoke(() => Play(file)); return; }
        try
        {
            if (file.Length > 0 && File.Exists(file))
            {
                _own?.Close();
                var p = _own = new MediaPlayer { Volume = 1 };
                // a whole song picked by mistake shouldn't play on
                var stop = new DispatcherTimer { Interval = TimeSpan.FromSeconds(6) };
                stop.Tick += (_, _) => { stop.Stop(); p.Close(); };
                p.MediaOpened += (_, _) => Log.Information("Message sound: playing the user's own file");
                p.MediaFailed += (_, e) => { Log.Warning("Message sound: {File} can't be played ({Err}), so Bolt's own", Path.GetFileName(file), e.ErrorException?.Message); stop.Stop(); Play(); };
                p.Open(new Uri(file));
                p.Play();
                stop.Start();
                return;
            }
            _chime = new SoundPlayer(new MemoryStream(Ringer.Wave(Chime(), 0.6)));
            _chime.Play();
        }
        catch (Exception ex) { Log.Warning(ex, "Message sound: not played"); }
    }

    /// <summary>Two soft wooden notes going up, half a second in all.</summary>
    static double[] Chime()
    {
        const int rate = Ringer.Rate;
        var x = new double[(int)(rate * 0.75)];
        foreach (var (note, start, loud) in new[] { (987.77, 0.0, 0.8), (1479.98, 0.115, 1.0) })
        {
            int at = (int)(rate * start);
            double f = 2 * Math.PI * note / rate;
            for (int i = at; i < x.Length; i++)
            {
                double t = (i - at) / (double)rate, soft = Math.Min(1, t / 0.003), end = Math.Min(1, (x.Length - i) / (0.05 * rate));
                x[i] += loud * soft * end * (Math.Exp(-9 * t) * Math.Sin(f * (i - at)) + 0.18 * Math.Exp(-30 * t) * Math.Sin(3.9 * f * (i - at)) + 0.12 * Math.Exp(-12 * t) * Math.Sin(2 * f * (i - at)));
            }
        }
        return x;
    }
}
