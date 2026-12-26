using System.Runtime.InteropServices;
using System.Windows.Threading;
using Bolt.Shell.Core;
using Bolt.Shell.Sense;
using Bolt.Shell.Tools;
using Serilog;

namespace Bolt.Shell.Island;

/// <summary>Alarms and finished timers: they ring until someone stops them. And a reminder that came while nobody was there is said again.</summary>
public sealed partial class IslandWindow
{
    /// <summary>What is ringing. <paramref name="Quiet"/>: only the card, until the user is back at the PC.</summary>
    sealed record Ringing(string Title, string Label, bool Alarm, DateTime Since, string Name = "", bool Quiet = false);

    Ringing? _ringing;
    readonly Queue<Ringing> _ringNext = new();
    (Ringing Ring, DateTime Stopped)? _lastRing;      // "snooze", said just after it was stopped
    Ringer? _ringer;
    DispatcherTimer? _backTimer;

    void Ring(Ringing r)
    {
        Log.Information("Ring: {Title} ({Label}){Quiet}", r.Title, r.Label, r.Quiet ? ", quietly" : "");
        if (_ringing is { } now)
        {
            if (!now.Quiet || r.Quiet) { _ringNext.Enqueue(r); return; }
            _ringNext.Enqueue(now);                   // a real alarm goes before a reminder that waits
        }
        _ringing = r;
        if (r.Quiet) WaitForReturn();
        if (!_ai) ShowRest();                         // while Bolt is busy with a request: when that is done
    }

    /// <summary>Called whenever the island goes back to rest: the card of what's ringing, or null.</summary>
    IslandContent? RingCard()
    {
        if (_ringing is not { } r) return null;
        if (!r.Quiet) (_ringer ??= new Ringer(_ui)).Start(r.Alarm, r.Since);
        return IslandContent.ForRing(r.Title, r.Label);
    }

    /// <summary>Stops the sound and the card. The next one that is waiting starts.</summary>
    void StopRing(string how)
    {
        if (_ringing is not { } r) return;
        Log.Information("Ring: stopped ({How})", how);
        _ringer?.Stop();
        _lastRing = (r, DateTime.Now);
        _ringing = _ringNext.TryDequeue(out var next) ? next with { Since = DateTime.Now } : null;
        if (_ringing is { Quiet: true }) WaitForReturn();
    }

    void StopAllRings(string how) { _ringNext.Clear(); StopRing(how); }

    /// <summary>What the user says while something rings, or right after. True when that was all.</summary>
    bool HeardWhileRinging(string text)
    {
        if (VoiceCommands.Snooze(text) is int min)
        {
            var r = _ringing ?? (_lastRing is { } l && DateTime.Now - l.Stopped < TimeSpan.FromMinutes(10) ? l.Ring : null);
            if (r is null) return false;
            if (_ringing is not null) StopRing("snoozed");
            _lastRing = null;
            string span = Spoken(TimeSpan.FromMinutes(min));
            if (r.Alarm || r.Quiet)
            {
                // kept with the other alarms, so it survives a restart of Bolt
                var at = DateTime.Now.AddMinutes(min).AddSeconds(29);
                var (ok, why) = Watches.Add(new Watch(Guid.NewGuid().ToString("N")[..8], text, "time", At: at.ToString("HH:mm"), Say: r.Alarm ? "Your alarm" : r.Title, Created: DateTime.Now));
                if (!ok) { Fail("I couldn't snooze it", why, "I couldn't snooze it."); return true; }
            }
            else { CountdownTimer.Go(TimeSpan.FromMinutes(min), r.Name); ArmUtil(); }
            Reply(r.Quiet ? "Later, then" : "Snoozed", $"Again in {span}", $"OK, again in {span}.");
            return true;
        }
        if (_ringing is null) return false;
        bool stop = VoiceCommands.StopsRing(text);
        StopRing(stop ? "voice" : "the user said something else");
        if (!stop) return false;                       // "what's the weather": they're there, so the sound ends and the question is answered
        Done("Stopped", "");
        return true;
    }

    // ------------------------------------------------------------------ reminders while the user is away

    static readonly TimeSpan Away = TimeSpan.FromSeconds(90);

    /// <summary>The user hasn't touched the PC for a while, so a reminder that is said once may reach nobody.</summary>
    static bool NobodyHere() => Idle() > Away;

    void WaitForReturn()
    {
        _backTimer ??= new DispatcherTimer(TimeSpan.FromSeconds(3), DispatcherPriority.Background, (_, _) => CheckReturn(), _ui);
        _backTimer.Start();
    }

    void CheckReturn()
    {
        if (_ringing is not { Quiet: true } r) { _backTimer!.Stop(); return; }
        if (_ai || LockedPc.Now || Idle() > TimeSpan.FromSeconds(4)) return;
        _backTimer!.Stop();
        var missed = new List<Ringing> { r };
        missed.AddRange(_ringNext.Where(x => x.Quiet));
        _ringNext.Clear();
        StopRing("the user is back");
        BeginSession();
        _watchRun = true;
        _heard = $"(Bolt Watch) {r.Title}";
        if (_settings.Current.Voice && VoiceAgent.Problem() is null) Agent().Start();
        Reply(r.Title, missed.Count > 1 ? $"And {missed.Count - 1} more while you were away" : r.Label, $"While you were away: {string.Join(". ", missed.Select(m => m.Title))}.");
    }

    [StructLayout(LayoutKind.Sequential)] struct LastInput { public uint Size, Time; }
    [DllImport("user32")] static extern bool GetLastInputInfo(ref LastInput i);
    static TimeSpan Idle()
    {
        var i = new LastInput { Size = (uint)Marshal.SizeOf<LastInput>() };
        return GetLastInputInfo(ref i) ? TimeSpan.FromMilliseconds(unchecked((uint)Environment.TickCount - i.Time)) : TimeSpan.Zero;
    }
}
