namespace Bolt.Shell.Core;

public enum UtilKind { Timer, Stopwatch }
public enum TimerState { Off, Running, Paused, Done }

/// <summary>What the island shows for a running utility (compact pill, expanded card or the second bubble).</summary>
public sealed record UtilView(UtilKind Kind, TimeSpan Time, double Progress, bool Running, string Label, TimeSpan? Lap = null);

/// <summary>A countdown. Time comes from the system clock, so sleep or a busy UI thread can't make it drift.</summary>
public sealed class CountdownTimer
{
    DateTime _endsAt;
    TimeSpan _left;
    /// <summary>The timer that was started last, so that the AI can say how much is left.</summary>
    public static CountdownTimer? Latest { get; private set; }
    public TimerState State { get; private set; }
    public TimeSpan Duration { get; private set; }

    public TimeSpan Remaining => State switch
    {
        TimerState.Running => _endsAt - DateTime.UtcNow is var r && r > TimeSpan.Zero ? r : TimeSpan.Zero,
        TimerState.Paused => _left,
        _ => TimeSpan.Zero,
    };

    public bool Active => State is TimerState.Running or TimerState.Paused;
    public double Progress => Duration <= TimeSpan.Zero ? 0 : Math.Clamp(Remaining / Duration, 0, 1);

    public void Start(TimeSpan d) { Latest = this; Duration = d; _endsAt = DateTime.UtcNow + d; State = TimerState.Running; }
    public void Pause() { if (State != TimerState.Running) return; _left = Remaining; State = TimerState.Paused; }
    public void Resume() { if (State != TimerState.Paused) return; _endsAt = DateTime.UtcNow + _left; State = TimerState.Running; }
    public void Add(TimeSpan d)
    {
        if (State == TimerState.Running) _endsAt += d; else if (State == TimerState.Paused) _left += d; else return;
        Duration += d;
    }
    public void Cancel() => State = TimerState.Off;
    /// <summary>Running and reached zero: becomes Done (true once).</summary>
    public bool CheckDone()
    {
        if (State != TimerState.Running || Remaining > TimeSpan.Zero) return false;
        State = TimerState.Done;
        return true;
    }
    public void Dismiss() { if (State == TimerState.Done) State = TimerState.Off; }

    public UtilView View() => new(UtilKind.Timer, Remaining, Progress, State == TimerState.Running, Label(Duration));

    public static string Label(TimeSpan d) => d.TotalMinutes >= 60
        ? (d.Minutes == 0 ? $"{(int)d.TotalHours} h" : $"{(int)d.TotalHours} h {d.Minutes} min")
        : $"{Math.Max(1, (int)Math.Round(d.TotalMinutes))} min";
}

/// <summary>A stopwatch with laps.</summary>
public sealed class StopwatchModel
{
    readonly System.Diagnostics.Stopwatch _sw = new();
    readonly List<TimeSpan> _laps = new();   // lap end times
    public bool Running => _sw.IsRunning;
    public bool Active { get; private set; }
    public TimeSpan Elapsed => _sw.Elapsed;
    public IReadOnlyList<TimeSpan> Laps => _laps;

    public void Start() { Active = true; _sw.Start(); }
    public void Pause() => _sw.Stop();
    public void Reset() { _sw.Reset(); _laps.Clear(); Active = false; }
    public void Lap() { if (_sw.IsRunning) _laps.Add(_sw.Elapsed); }

    public UtilView View() => new(UtilKind.Stopwatch, Elapsed, 0, Running, _laps.Count > 0 ? $"Lap {_laps.Count + 1}" : "Stopwatch",
        _laps.Count > 0 ? Elapsed - _laps[^1] : null);
}

public static class TimeText
{
    /// <summary>"4:05", "1:04:05"; tenths adds ".3".</summary>
    public static string Format(TimeSpan t, bool tenths = false, bool roundUp = false)
    {
        if (roundUp && t.Ticks % TimeSpan.TicksPerSecond != 0) t = TimeSpan.FromSeconds(Math.Ceiling(t.TotalSeconds));
        string s = t.TotalHours >= 1 ? $"{(int)t.TotalHours}:{t.Minutes:00}:{t.Seconds:00}" : $"{(int)t.TotalMinutes}:{t.Seconds:00}";
        return tenths ? s + $".{t.Milliseconds / 100}" : s;
    }
}
