using System.IO;
using System.Text.Json;
using System.Windows.Threading;
using Bolt.Shell.Core;
using Serilog;

namespace Bolt.Shell.Tools;

/// <summary>
/// How careful Bolt must be with one tool call. Decided here in the shell from the tool and its arguments, so a voice
/// command or (from M2) an AI model can never skip it.
/// </summary>
public enum Risk
{
    /// <summary>Opens, searches, shows, switches: runs straight away.</summary>
    Safe,
    /// <summary>Changes something the user can see and undo (rename, move, copy, new folder): runs, is shown, and "undo" reverses it.</summary>
    Change,
    /// <summary>Recycle Bin, closing apps, sleep, restart, shut down: waits for a spoken "yes" or a click on Allow.</summary>
    Risky,
}

/// <summary>What a tool did. Title is short (the island's first line and what Bolt says); Detail is the second line.</summary>
public sealed record ToolResult(bool Ok, string Title, string Detail = "")
{
    public static ToolResult Fail(string title, string detail = "") => new(false, title, detail);
}

/// <summary>One argument a tool takes; Choices limits it to fixed words (the AI sees them in M2).</summary>
public sealed record ToolParam(string Name, string Description, bool Required = false, string[]? Choices = null);

/// <summary>A request to run a tool: its name and string arguments (the same shape an AI tool call will have).</summary>
public sealed record ToolCall(string Name, IReadOnlyDictionary<string, string> Args)
{
    public ToolCall(string name, params (string Key, string Value)[] args)
        : this(name, args.Where(a => !string.IsNullOrWhiteSpace(a.Value)).ToDictionary(a => a.Key, a => a.Value)) { }

    public string Arg(string key) => Args.TryGetValue(key, out var v) ? v.Trim() : "";
}

/// <summary>
/// What a running tool may use: the UI thread, a way to show progress on the island, and a way to ask the user
/// yes or no (question, detail → true only on a clear yes). Without Confirm, risky tools refuse.
/// </summary>
public sealed record ToolContext(Dispatcher Ui, Action<string> Progress, Func<string, string, Task<bool>>? Confirm = null);

/// <summary>What a risky tool will do, worked out before anything changes: the question to ask, and the action.</summary>
public sealed record Prepared(string Question, string Detail, Func<Task<ToolResult>> Go);

/// <summary>
/// A tool whose calls can be risky. The registry calls Prepare (find the file, check it's allowed), asks the user,
/// and only then calls Go, so no risky action can skip the question.
/// </summary>
public interface IRiskyTool : ITool
{
    /// <summary>A failed result if it can't or mustn't be done (nothing changed), else what to ask and do.</summary>
    Task<(ToolResult? Problem, Prepared? Plan)> PrepareAsync(ToolCall call, ToolContext ctx);
}

public interface ITool
{
    string Name { get; }
    /// <summary>One sentence for the AI planner (M2): what it does and when to use it.</summary>
    string Description { get; }
    IReadOnlyList<ToolParam> Params { get; }
    /// <summary>False for a tool that only Bolt's own rules may use, because its result must not go to the AI.</summary>
    bool ForAi => true;
    Risk RiskOf(ToolCall call);
    Task<ToolResult> RunAsync(ToolCall call, ToolContext ctx);
}

/// <summary>
/// Every action Bolt takes on the PC goes through here: the safety check, the run, and one line in the action log.
/// Voice commands use it now; the AI planner (M2) will call the same tools by name.
/// </summary>
public static class ToolRegistry
{
    static readonly Dictionary<string, ITool> Tools = new(StringComparer.OrdinalIgnoreCase);

    static ToolRegistry()
    {
        foreach (var t in FileTools.All().Concat(WindowTools.All()).Concat(ChangeTools.All()).Concat(SystemTools.All()).Concat(UiTools.All()).Concat(MemoryTools.All()).Concat(ScreenTools.All()).Concat(WeatherTools.All()).Concat(EverydayTools.All()).Concat(HandyTools.All()).Concat(WatchTools.All())) Tools[t.Name] = t;
    }

    public static IEnumerable<ITool> All => Tools.Values;

    /// <summary>What the user said for the call now running (Bolt Watch keeps it with the watch).</summary>
    public static string CurrentRequest { get; private set; } = "";

    public static async Task<ToolResult> RunAsync(ToolCall call, ToolContext ctx, string request)
    {
        var clock = System.Diagnostics.Stopwatch.StartNew();
        CurrentRequest = request;
        if (!Tools.TryGetValue(call.Name, out var tool))
            return Logged(request, call, Risk.Safe, ToolResult.Fail("I can't do that yet", $"No tool called {call.Name}"), clock);
        foreach (var p in tool.Params.Where(p => p.Required && call.Arg(p.Name).Length == 0))
            return Logged(request, call, Risk.Safe, ToolResult.Fail("Something is missing", $"{call.Name} needs {p.Name}"), clock);
        var risk = tool.RiskOf(call);
        ToolResult r;
        try
        {
            if (risk == Risk.Risky)
            {
                if (tool is not IRiskyTool risky || ctx.Confirm is null)
                    return Logged(request, call, risk, ToolResult.Fail("That needs your OK", "Bolt can't ask you here, so nothing was done"), clock);
                var (problem, plan) = await risky.PrepareAsync(call, ctx);
                if (problem is not null || plan is null) return Logged(request, call, risk, problem ?? ToolResult.Fail("I can't do that"), clock);
                clock.Stop();   // the time spent waiting for the answer isn't the tool's
                bool yes = await ctx.Confirm(plan.Question, plan.Detail);
                clock.Start();
                Log.Information("Tool {Name}: asked “{Question}” → {Answer}", call.Name, plan.Question, yes ? "yes" : "no");
                r = yes ? await plan.Go() : Declined;
            }
            else r = await tool.RunAsync(call, ctx);
        }
        catch (Exception ex)
        {
            Log.Warning(ex, "Tool {Name} failed", call.Name);
            r = ToolResult.Fail("Something went wrong", ex.Message);
        }
        return Logged(request, call, risk, r, clock);
    }

    /// <summary>The user said no (or didn't answer): nothing was changed. Detail starts with "declined".</summary>
    public static readonly ToolResult Declined = ToolResult.Fail("OK, I left it alone", "declined: the user said no, nothing was changed");

    static ToolResult Logged(string request, ToolCall call, Risk risk, ToolResult r, System.Diagnostics.Stopwatch clock)
    {
        if (Messages.IsPersonal(call))          // somebody's number, or the words of a message: not in the log or the action list
        {
            Log.Information("Tool {Name} → {Ok} ({Ms} ms)", call.Name, r.Ok ? "ok" : "failed", clock.ElapsedMilliseconds);
            ActionLog.Write($"({call.Name})", new ToolCall(call.Name), risk, r with { Title = "", Detail = "" }, clock.ElapsedMilliseconds);
            return r;
        }
        Log.Information("Tool {Name} {Args} → {Ok} {Title} · {Detail} ({Ms} ms)",
            call.Name, JsonSerializer.Serialize(call.Args), r.Ok ? "ok" : "failed", r.Title, r.Detail, clock.ElapsedMilliseconds);
        ActionLog.Write(request, call, risk, r, clock.ElapsedMilliseconds);
        return r;
    }

    /// <summary>The tools in the OpenAI "tools" format, for the AI planner (M2).</summary>
    /// <remarks>
    /// A free Groq key allows 8,000 tokens a minute, so this is kept short: what many tools share ("app", "kind", "in", "what") is
    /// explained once, in <see cref="Shared"/>.
    /// </remarks>
    /// <summary>The AI sometimes writes null for something it leaves out, and Groq refused the whole answer for that (400, 2026-12-26).</summary>
    static object Text(ToolParam p) => p.Required ? "string" : new[] { "string", "null" };

    public static string Schema() => JsonSerializer.Serialize(Tools.Values.Where(t => t.ForAi).Select(t => new
    {
        type = "function",
        function = new
        {
            name = t.Name,
            description = t.Description,
            parameters = new
            {
                type = "object",
                properties = t.Params.ToDictionary(p => p.Name, p => t.Name != "add_watch" && (p.Name is "app" or "kind" or "in" or "what" || p.Description.StartsWith("Words from the file"))
                    ? new { type = Text(p) }
                    : p.Choices is { } c
                    ? (object)new { type = Text(p), description = p.Description, @enum = p.Required ? c : [.. c, null!] }
                    : new { type = Text(p), description = p.Description }),
                required = t.Params.Where(p => p.Required).Select(p => p.Name).ToArray(),
            },
        },
    }));

    /// <summary>For the AI's instructions: the arguments that mean the same in every tool.</summary>
    public static string Shared =>
        "Arguments that mean the same in every tool: app = the app's name (\"Chrome\"), empty for the window in front; " +
        "in = a folder to look inside, only if the user said where (\"downloads\" or a full path); " +
        $"kind = the type of file, only if the user said one: {string.Join(", ", FileIndex.Kinds.Keys)}; " +
        "what = file or folder, only if the user said which; " +
        "name (of a file or folder) = words from its name (\"tax 2026\") or its full path, one item only, never \"all\".";
}

/// <summary>
/// %LOCALAPPDATA%\Bolt\actions.jsonl: one line per action (time, what was asked, tool, arguments, risk, result).
/// Stays on this PC; lines older than 30 days are dropped when Bolt starts.
/// </summary>
public static class ActionLog
{
    public static string FilePath => Path.Combine(SettingsStore.DataDir, "actions.jsonl");
    static readonly object Gate = new();
    static bool _pruned;

    public static void Write(string request, ToolCall call, Risk risk, ToolResult r, long ms)
    {
        var line = JsonSerializer.Serialize(new
        {
            time = DateTimeOffset.Now.ToString("o"), request, tool = call.Name, args = call.Args,
            risk = risk.ToString().ToLowerInvariant(), ok = r.Ok, title = r.Title, detail = r.Detail, ms,
        });
        lock (Gate)
        {
            try
            {
                if (!_pruned) { _pruned = true; Prune(); }
                File.AppendAllText(FilePath, line + Environment.NewLine);
            }
            catch (Exception ex) { Log.Warning(ex, "Action log not written"); }
        }
    }

    static void Prune()
    {
        if (!File.Exists(FilePath)) return;
        var cutoff = DateTimeOffset.Now.AddDays(-30);
        var lines = File.ReadAllLines(FilePath);
        var keep = lines.Where(l =>
        {
            try { return JsonDocument.Parse(l).RootElement.GetProperty("time").GetDateTimeOffset() >= cutoff; }
            catch { return false; }
        }).ToArray();
        if (keep.Length != lines.Length) File.WriteAllLines(FilePath, keep);
    }
}
