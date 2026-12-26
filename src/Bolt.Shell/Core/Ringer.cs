using System.IO;
using System.Media;
using System.Windows.Threading;
using Bolt.Shell.Sense;
using Serilog;

namespace Bolt.Shell.Core;

/// <summary>
/// The sound of an alarm or a finished timer: a short tune, a pause (in which "Hey Bolt, stop" can be heard), and again until someone stops it.
/// The tune is worked out here, so it is nobody else's recording.
/// </summary>
public sealed class Ringer
{
    public static readonly TimeSpan TimerRings = TimeSpan.FromMinutes(1), AlarmRings = TimeSpan.FromMinutes(10);
    internal const int Rate = 44100;
    static readonly TimeSpan Cycle = TimeSpan.FromSeconds(5);         // about half of it is quiet

    readonly DispatcherTimer _tick;
    SoundPlayer? _player;                  // kept, or the sound is collected while it plays
    bool _alarm;
    (float Level, bool Muted)? _before;    // what an alarm turned up, to put back afterwards
    const float Loud = 0.5f;

    public Ringer(Dispatcher ui)
    {
        _tick = new DispatcherTimer(DispatcherPriority.Normal, ui) { Interval = Cycle };
        _tick.Tick += (_, _) => Once();
    }

    public DateTime Since { get; private set; }
    public bool Ringing => _tick.IsEnabled;

    /// <param name="since">when it first rang: after a pause (the user said something) it goes on, and doesn't start the ten minutes again</param>
    public void Start(bool alarm, DateTime since)
    {
        if (_tick.IsEnabled || DateTime.Now - since > (alarm ? AlarmRings : TimerRings)) return;
        _alarm = alarm; Since = since;
        Log.Information("Ringing ({What})", alarm ? "alarm" : "timer");
        if (alarm) TurnUp();
        _tick.Start();
        WakeTimer.StayAwake(true);
        Once();
    }

    public void Stop()
    {
        if (!_tick.IsEnabled) return;
        _tick.Stop();
        WakeTimer.StayAwake(false);
        try { _player?.Stop(); } catch (InvalidOperationException) { }
        _player = null;
        PutBack();
    }

    void Once()
    {
        var rung = DateTime.Now - Since;
        if (rung > (_alarm ? AlarmRings : TimerRings)) { Log.Information("Ringing: nobody came, quiet now"); Stop(); return; }
        // an alarm starts softly and is at full strength after half a minute
        double gain = _alarm ? Math.Clamp(0.25 + 0.75 * rung.TotalSeconds / 30, 0.25, 1) : 0.7;
        try
        {
            _player = new SoundPlayer(new MemoryStream(Wav(_alarm, gain)));
            _player.Play();
        }
        catch (Exception ex) { Log.Warning(ex, "Ringing: no sound"); SystemSounds.Exclamation.Play(); }
    }

    /// <summary>A muted PC would let its owner oversleep: an alarm (never a timer) turns the sound up to half, and back afterwards.</summary>
    async void TurnUp()
    {
        if (_before is not null || await VolumeControl.GetAsync() is not { } v || !_tick.IsEnabled) return;
        if (!v.Muted && v.Level >= Loud - 0.1f) return;
        _before = v;
        Log.Information("Ringing: the sound was {Level:0}%{Muted}, up to 50% for the alarm", v.Level * 100, v.Muted ? " and muted" : "");
        VolumeControl.Set(Math.Max(v.Level, Loud), false);
    }

    async void PutBack()
    {
        if (_before is not { } old) return;
        _before = null;
        // changed by hand in the meantime: then that is what the user wants
        if (await VolumeControl.GetAsync() is { } now && !now.Muted && Math.Abs(now.Level - Math.Max(old.Level, Loud)) < 0.02f) VolumeControl.Set(old.Level, old.Muted);
    }

    /// <summary>One round as a WAV: bell-like notes going up, twice for a timer, three times for an alarm.</summary>
    public static byte[] Wav(bool alarm, double gain)
    {
        double[] notes = alarm ? [1046.5, 1318.5, 1568.0, 2093.0] : [1318.5, 1568.0, 2093.0];
        double step = alarm ? 0.11 : 0.15, round = alarm ? 0.72 : 0.9;
        int rounds = alarm ? 3 : 2;
        var x = new double[(int)(Rate * (rounds * round + 0.6))];
        for (int r = 0; r < rounds; r++)
            for (int n = 0; n < notes.Length; n++)
            {
                int at = (int)(Rate * (r * round + n * step));
                double f = 2 * Math.PI * notes[n] / Rate;
                for (int i = at; i < x.Length; i++)
                {
                    double t = (i - at) / (double)Rate;
                    if (t > 0.9) break;
                    double soft = Math.Min(1, t / 0.004);                       // no click at the start
                    x[i] += soft * (Math.Exp(-6 * t) * Math.Sin(f * (i - at)) + 0.25 * Math.Exp(-14 * t) * Math.Sin(2.76 * f * (i - at)));
                }
            }
        return Wave(x, gain);
    }

    /// <summary>These sound samples as a WAV file, as loud as asked.</summary>
    internal static byte[] Wave(double[] x, double gain)
    {
        double peak = x.Max(Math.Abs);
        using var m = new MemoryStream();
        using var w = new BinaryWriter(m);
        w.Write("RIFF"u8); w.Write(36 + x.Length * 2); w.Write("WAVEfmt "u8); w.Write(16); w.Write((short)1); w.Write((short)1);
        w.Write(Rate); w.Write(Rate * 2); w.Write((short)2); w.Write((short)16); w.Write("data"u8); w.Write(x.Length * 2);
        foreach (double v in x) w.Write((short)(v / peak * 0.85 * gain * short.MaxValue));
        w.Flush();
        return m.ToArray();
    }
}
