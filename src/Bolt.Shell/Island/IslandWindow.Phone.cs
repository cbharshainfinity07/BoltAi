using System.Windows.Threading;
using Bolt.Shell.Core;
using Bolt.Shell.Remote;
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
            Log.Information("Phone: {Text}", text);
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
        Log.Information("Phone: {Text}", text);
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

    /// <summary>The whole answer in words: the island's two lines, or what would have been said if that is more.</summary>
    static string ForPhone(string title, string detail, string speech) =>
        speech.Length > title.Length + detail.Length + 2 ? speech : detail.Length > 0 ? $"{title}\n{detail}" : title;
}
