using System.Text.RegularExpressions;
using System.Windows.Threading;
using Bolt.Shell.Core;
using Bolt.Shell.Sense;
using Bolt.Shell.Tools;
using Serilog;

namespace Bolt.Shell.Island;

/// <summary>
/// Bolt Watch on the island: when a watch's moment comes, Bolt shows it, says it, and runs its action as a voice
/// session of its own (so risky actions still ask). A watch that fires while Bolt is busy waits its turn.
/// </summary>
public sealed partial class IslandWindow
{
    readonly Queue<(Watch W, string What, string File)> _watchQueue = new();
    DispatcherTimer? _watchRetry;
    /// <summary>This session runs a watch whose shut down / restart / sleep the user approved when making it.</summary>
    bool _watchPowerOk;
    /// <summary>The question up now is a countdown: it goes ahead unless the user clearly says stop.</summary>
    bool _askCountdown;

    static readonly Regex PowerQuestion = new(@"^(Shut down|Restart|Put the PC to sleep)", RegexOptions.IgnoreCase);

    /// <summary>Called once by App after the island exists.</summary>
    public void StartWatches()
    {
        Watches.Fired += (w, what, file) => { _watchQueue.Enqueue((w, what, file)); RunQueuedWatch(); };
        Watches.Changed += () => _ui.BeginInvoke(MarkWatches);
        Watches.Start(_ui);
        MarkWatches();
    }

    // ------------------------------------------------------------------ the mark in the bubble, and its list
    WatchMark? _watchMark;
    List<string> _watchIds = [];     // the rows on the card, in order
    long _stoppedAt;

    void MarkWatches()
    {
        var all = Watches.All();
        _watchMark = all.Count == 0 ? null : new WatchMark(all[^1].When, all.Count);
        if (_content.Id == IslandStateId.Watching) { if (all.Count == 0) ShowRest(); else RefreshList(); }
        else Push();
    }

    /// <summary>A resting island shows that Bolt is waiting for something, unless a timer or a second player has the bubble.</summary>
    IslandContent WithWatch(IslandContent c)
    {
        if (c.Id is not (IslandStateId.Idle or IslandStateId.MediaCompact or IslandStateId.TimerCompact or IslandStateId.StopwatchCompact or IslandStateId.ShelfCompact)) return c;
        if (c.Watch is not null) c = c.Util is not null && c.Id == IslandStateId.MediaCompact ? c with { Watch = null } : c with { Watch = null, Split = false };
        return _watchMark is { } m && !c.Split ? c with { Split = true, Watch = m } : c;
    }

    public void ShowWatches() { _listOff = 0; ShowContent(WatchCard()); }

    IslandContent WatchCard()
    {
        var all = Watches.All();
        _watchIds = [.. all.Select(w => w.Id)];
        var rows = all.Select(w =>
        {
            string then = w.Do.Length > 0 ? w.Do : w.FileAction.Length > 0 ? $"{w.FileAction} it{(w.To.Length > 0 ? $" to {w.To}" : "")}" : "";
            string s = then.Length > 0 ? $"{w.Short}, then {then}" : w.Short;
            return new ListRow(char.ToUpper(s[0]) + s[1..], "");
        }).ToList();
        _listOff = Math.Clamp(_listOff, 0, Math.Max(0, rows.Count - IslandContent.MaxOutputRows));
        return IslandContent.ForList(IslandStateId.Watching, "Waiting for", "", "", rows, _listOff) with { Watch = _watchMark };
    }

    void ClickWatches(float x, float y)
    {
        int n = Math.Clamp(_watchIds.Count - _listOff, 0, IslandContent.MaxOutputRows);
        var (bx, by, bw, bh) = CardBox(_content.ExpandedH);
        var r = OutputRects.For(bx, by, bw, bh, n);
        for (int i = 0; i < n; i++)
        {
            if (!Hit(r.Rows[i], x, y, 1)) continue;
            // only the × stops a watch; the rows move up afterwards, so the second half of a double click must not stop the next one
            if (x < r.Rows[i].X + r.Rows[i].W - 36 || Environment.TickCount64 - _stoppedAt < 600) return;
            _stoppedAt = Environment.TickCount64;
            Watches.Remove(_watchIds[_listOff + i]);
            return;
        }
        ShowRest();
    }

    void RunQueuedWatch()
    {
        if (_watchQueue.Count == 0) return;
        if (_ai)
        {
            // busy (the user is talking to Bolt): try again in a moment
            _watchRetry ??= new DispatcherTimer(TimeSpan.FromSeconds(2), DispatcherPriority.Background, (_, _) => { _watchRetry!.Stop(); RunQueuedWatch(); }, _ui);
            _watchRetry.Start();
            return;
        }
        var (w, what, file) = _watchQueue.Dequeue();
        RunWatch(w, what, file);
    }

    async void RunWatch(Watch w, string what, string file)
    {
        bool onTime = w.When == "time" && w.Do.Length == 0 && what.StartsWith("It's ");
        if (onTime && WatchTools.IsAlarm(w)) { Ring(new Ringing(w.Say == "Time to wake up" ? w.Say : "Alarm", Watches.SayTime(w.At), true, DateTime.Now)); return; }
        if (Watches.Every(w.On) is not null && NobodyHere()) { Log.Information("Watch: {Id} skipped — nobody at the PC", w.Id); return; }     // "drink water every hour" is for somebody sitting here
        if (onTime && NobodyHere()) Ring(new Ringing(w.Say.Length > 0 ? w.Say : "Your reminder", $"Reminder for {Watches.SayTime(w.At)}", false, DateTime.Now, Quiet: true));
        BeginSession();
        _watchRun = true;
        _watchPowerOk = w.Approved;
        int session = _session;
        _heard = $"(Bolt Watch) {(w.Spoken.Length > 0 ? w.Spoken : w.Short)}";
        Log.Information("Voice: watch {Id} — {What}", w.Id, what);
        if (_settings.Current.Voice && VoiceAgent.Problem() is null) Agent().Start();   // to speak, and to hear yes or no

        string title = w.Say.Length > 0 ? w.Say : what;
        string detail = w.Say.Length > 0 ? what : w.Repeat ? "Bolt Watch · every time" : "Bolt Watch";

        // a new file: move, copy or open it (by its full path: Windows Search hasn't seen it yet)
        if (w.FileAction.Length > 0 && file.Length > 0)
        {
            ShowAi(IslandStateId.AiExecuting, title, "Bolt Watch");
            var call = w.FileAction == "open"
                ? new ToolCall("open_file", ("name", file))
                : new ToolCall(w.FileAction == "move" ? "move_item" : "copy_item", ("name", file), ("to", w.To));
            var ctx = new ToolContext(_ui, msg => _ui.Invoke(() => { if (_ai && session == _session) ShowAi(IslandStateId.AiExecuting, msg); }), AskAsync);
            var r = await ToolRegistry.RunAsync(call, ctx, _heard);
            if (!_ai || session != _session) return;
            if (r.Ok) Reply(r.Title, what, r.Title);
            else Fail(r.Title, r.Detail, r.Title);
            return;
        }

        // a command: shown first, then run as if the user had said it
        if (w.Do.Length > 0)
        {
            ShowAi(IslandStateId.AiExecuting, title, $"Bolt Watch · {w.Do}");
            var t = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1.5) };
            t.Tick += (_, _) => { t.Stop(); if (_ai && session == _session) OnHeard(w.Do, 0); };
            t.Start();
            return;
        }

        // just tell
        Reply(title, detail, w.Say.Length > 0 ? $"{w.Say}. {what}" : what);
    }
}
