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
        Watches.Start(_ui);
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
        BeginSession();
        _devSession = false;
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
