using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Bolt.Shell.Core;
using Bolt.Shell.Sense;
using Serilog;
using Windows.System.Power;

namespace Bolt.Shell.Tools;

/// <summary>What the planner ended with: the sentence to say, and why it stopped if it failed.</summary>
public sealed record PlanOutcome(bool Ok, string Answer, int Steps, string Problem = "");

/// <summary>
/// Phase 7 M2: the smart path. A request the quick commands don't know goes to Groq (the user's own key) with the
/// tool list; the model picks one tool at a time, Bolt runs it through <see cref="ToolRegistry"/> (so the safety gate
/// and the action log still apply) and sends the result back, until the model answers. At most <see cref="MaxSteps"/>.
/// Sent: the request, the date and time, and the app names and titles of open windows. Never files, audio or screens.
/// </summary>
public sealed class Planner(string model)
{
    const string WebModel = "openai/gpt-oss-20b";
    const int MaxSteps = 8;
    static readonly HttpClient Http = new(Core.SteadyHttp.Packed()) { BaseAddress = new Uri("https://api.groq.com/openai/v1/"), Timeout = TimeSpan.FromSeconds(40) };

    /// <summary>True when the user has saved at least one Groq key.</summary>
    public static bool HasKey => GroqKeys.Any;

    /// <summary>Settings › Save: a free call (the model list) that tells whether Groq accepts the key.</summary>
    public static async Task<(bool Ok, string Why)> CheckKeyAsync(string key)
    {
        try
        {
            using var req = new HttpRequestMessage(HttpMethod.Get, "models");
            req.Headers.Authorization = new("Bearer", key);
            using var res = await Http.SendAsync(req);
            Log.Information("Planner: key check → {Status}", (int)res.StatusCode);
            return res.StatusCode switch
            {
                HttpStatusCode.OK => (true, ""),
                HttpStatusCode.Unauthorized => (false, "Groq didn't accept that key. Copy it again from console.groq.com/keys."),
                _ => (false, $"Groq answered {(int)res.StatusCode}. Try again in a minute."),
            };
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException)
        {
            return (false, "Can't reach Groq. Check the internet connection.");
        }
    }

    static readonly JsonObject QuickTool = Function("quick_command",
        "Run one of Bolt's built-in commands, written as a short plain phrase. It opens apps and websites, searches sites, " +
        "controls music, volume, browser tabs and Do Not Disturb. Examples: \"open spotify\", \"open youtube.com\", " +
        "\"search lofi beats on youtube\" (shows results), \"search gmail for amazon\" (the way to find any email), \"play arijit singh songs on youtube\" (plays the top video), \"play shape of you on spotify\", \"pause\", \"next song\", \"volume 40\", " +
        "\"volume up\", \"mute\", \"new tab\", \"close tab\", \"reload\", \"do not disturb on\".",
        ("phrase", "The command, e.g. \"open spotify\""));

    static readonly JsonObject WebTool = Function("web_answer",
        "Search the web and get a short answer: facts, news, weather, scores, prices, anything that may have changed " +
        "or that you are not sure of.",
        ("question", "The question to look up, complete on its own, e.g. \"weather in Hyderabad today\""));

    /// <summary>Cuts what the tools gave to this many letters each. False when there was nothing to cut.</summary>
    public static bool Shorten(JsonArray messages, int most)
    {
        bool cut = false;
        foreach (var m in messages.OfType<JsonObject>())
            if (m["role"]?.GetValue<string>() == "tool" && m["content"]?.GetValue<string>() is { } c && c.Length > most) { m["content"] = c[..most] + "… (shortened)"; cut = true; }
        return cut;
    }

    static JsonObject Function(string name, string description, params (string Name, string Description)[] ps) => new()
    {
        ["type"] = "function",
        ["function"] = new JsonObject
        {
            ["name"] = name,
            ["description"] = description,
            ["parameters"] = new JsonObject
            {
                ["type"] = "object",
                ["properties"] = new JsonObject(ps.Select(p => KeyValuePair.Create(p.Name, (JsonNode?)new JsonObject { ["type"] = "string", ["description"] = p.Description }))),
                ["required"] = new JsonArray([.. ps.Select(p => (JsonNode)p.Name)]),
            },
        },
    };

    /// <summary>
    /// Plans and acts. <paramref name="quick"/> runs a quick-command phrase; <paramref name="step"/> is told each tool
    /// before it runs (for the island).
    /// </summary>
    public async Task<PlanOutcome> RunAsync(string request, ToolContext ctx, Func<string, Task<ToolResult>> quick,
        Action<int, ToolCall> step, CancellationToken ct, IReadOnlyList<(string User, string Bolt)>? earlier = null,
        IReadOnlyList<(string User, string Bolt)>? recent = null, IReadOnlyList<string>? maybe = null)
    {
        if (!GroqKeys.Any) return new(false, "I need a Groq key for that", 0, "Add your own key in Settings › Bolt AI");

        // a plain question about the world goes straight to the web search: planning first would only add a second or three, and use up the free limit
        if (earlier is not { Count: > 0 } && recent is not { Count: > 0 } && VoiceCommands.IsFactQuestion(request))
        {
            var clock0 = Stopwatch.StartNew();
            step(1, new ToolCall("web_answer", ("question", request)));
            var (fact, _) = await WebAnswerAsync(request + Unclear(maybe), ct);
            Log.Information("Planner: web answer for {Q} → {A}", request, fact ?? "nothing");
            if (fact is not null)
            {
                Log.Information("Planner: done after 1 step(s) in {Ms} ms, no second one needed: {Title}", clock0.ElapsedMilliseconds, fact);
                return new(true, fact, 1);
            }
        }

        var tools = JsonNode.Parse(ToolRegistry.Schema())!.AsArray();
        // Bolt Watch: "when X opens, set the brightness to 50" must make a watch, never act now. The AI once opened the
        // app and set the brightness straight away (2026-12-09), so for these it is only given the watch tools.
        _watchOnly = Core.VoiceCommands.IsWatchRequest(request) || (earlier ?? []).Any(e => Core.VoiceCommands.IsWatchRequest(e.User));
        if (_watchOnly)
        {
            foreach (var t in tools.ToList())
                if (t?["function"]?["name"]?.GetValue<string>() is not ("add_watch" or "list_watches" or "remove_watch")) tools.Remove(t);
            Log.Information("Planner: a watch request — only the watch tools are offered");
        }
        else
        {
            tools.Add(QuickTool.DeepClone());
            tools.Add(WebTool.DeepClone());
        }
        bool talk = !_watchOnly && earlier is not { Count: > 0 } && Core.VoiceCommands.IsSmallTalk(request);
        var messages = new JsonArray
        {
            new JsonObject { ["role"] = "system", ["content"] = SystemPrompt() },
            new JsonObject { ["role"] = "system", ["content"] = await Situation(ctx) },
        };
        if (recent is { Count: > 0 })
        {
            Log.Information("Planner: a follow-up, with {N} request(s) from the last minutes", recent.Count);
            messages.Add(new JsonObject { ["role"] = "system", ["content"] =
                "The user's requests from the last few minutes. They are finished: never do them again. Use them only to understand what the new " +
                "request leaves out (\"and tomorrow?\", \"close it\", \"what about Mumbai\"); if it stands on its own, ignore them.\n" +
                string.Join("\n", recent.Select(r => $"- User: {r.User} | Bolt: {r.Bolt}")) });
        }
        // the same session's earlier turns, so an answer to Bolt's question ("Hyderabad") is read with it
        foreach (var (user, bolt) in earlier ?? [])
        {
            messages.Add(new JsonObject { ["role"] = "user", ["content"] = user });
            messages.Add(new JsonObject { ["role"] = "assistant", ["content"] = bolt });
        }
        messages.Add(new JsonObject { ["role"] = "user", ["content"] = request + Unclear(maybe) });
        if (talk)
        {
            Log.Information("Planner: small talk — no tools are offered");
            messages.Add(new JsonObject { ["role"] = "system", ["content"] = "The user only told you how they are and asked for nothing, so nothing is done now. Answer like a kind friend in one or two short sentences; you may offer one thing you could do for them." });
        }

        _named = string.Join("\n", (recent ?? []).Concat(earlier ?? []).SelectMany(t => new[] { t.User, t.Bolt }).Append(request).Concat(maybe ?? []));
        _unsure = maybe is { Count: > 0 };
        var clock = Stopwatch.StartNew();
        int steps = 0;
        bool nudged = false;
        var did = new List<string>();
        for (int round = 0; round <= MaxSteps; round++)
        {
            var body = new JsonObject
            {
                ["model"] = model,
                ["messages"] = messages.DeepClone(),
                ["tools"] = tools.DeepClone(),
                ["tool_choice"] = round == MaxSteps ? "none" : "auto",   // out of steps: answer with what's done
                ["reasoning_effort"] = "low",
                ["max_completion_tokens"] = 1024,
            };
            if (talk) { body.Remove("tools"); body.Remove("tool_choice"); }
            var (reply, problem) = await PostAsync(body, ct);
            // GPT-OSS now and then writes a tool call Groq can't parse (400 "Parsing failed"); asking again usually works
            if (reply is null && Regex.IsMatch(problem.Detail, "Parsing failed|Tool call validation|Groq: 5"))
            {
                Log.Information("Planner: Groq couldn't use the model's output — asking once more");
                // it wanted a tool that isn't offered ("when Notepad opens, …": open_file, at once). The same question again gets the same answer
                // (2026-12-26), so say what went wrong
                if (Regex.Match(problem.Detail, @"attempted to call tool '([^']+)' which was not") is { Success: true } wrong && !talk)
                {
                    string offered = string.Join(", ", tools.Select(t => t?["function"]?["name"]?.GetValue<string>()).OfType<string>());
                    ((JsonArray)body["messages"]!).Add(new JsonObject
                    {
                        ["role"] = "system",
                        ["content"] = $"There is no tool {wrong.Groups[1].Value} for this request. Use only: {offered}." +
                            (offered.Contains("add_watch") ? " Nothing is to be done now: call add_watch once, with what to wait for, and put the action in its \"do\" in plain words." : ""),
                    });
                    if (round < MaxSteps) body["tool_choice"] = "required";
                }
                (reply, problem) = await PostAsync(body, ct);
            }
            // a long list of buttons (Gmail's) and a few steps are more than a free key takes at once (2026-12-31)
            if (reply is null && problem.Detail.StartsWith("Groq: 413") && Shorten(messages, 700))
            {
                Log.Information("Planner: too much at once — asking again with shorter results");
                body["messages"] = messages.DeepClone();
                (reply, problem) = await PostAsync(body, ct);
            }
            if (reply is null) return new(false, problem.Title, steps, Plain(problem.Detail));

            var msg = reply["choices"]?[0]?["message"];
            var calls = msg?["tool_calls"] as JsonArray;
            if (calls is null || calls.Count == 0)
            {
                string answer = Speakable(msg?["content"]?.GetValue<string>() ?? "");
                // "Chrome on … … …" with invisible letters in between (2026-12-26): what was done, in the tools' own words
                if (did.Count > 0 && Garbled(msg?["content"]?.GetValue<string>() ?? ""))
                {
                    Log.Information("Planner: a garbled answer — saying what was done instead");
                    answer = string.Join(". ", did.Distinct()) + ".";
                }
                // it sometimes stops mid-plan with no words ("side by side": snapped one window, said nothing, 2026-12-08)
                if (answer.Length == 0 && !nudged && round < MaxSteps)
                {
                    nudged = true;
                    Log.Information("Planner: empty reply — asking it to finish");
                    messages.Add(new JsonObject { ["role"] = "user", ["content"] = "Finish my request if anything is left to do, then tell me in one short sentence what you did." });
                    continue;
                }
                Log.Information("Planner: answered after {Steps} step(s) in {Ms} ms: {Answer}", steps, clock.ElapsedMilliseconds, answer);
                return answer.Length > 0 ? new(true, answer, steps) : new(false, "I didn't get an answer", steps, "The AI sent back nothing");
            }

            messages.Add(new JsonObject { ["role"] = "assistant", ["content"] = msg?["content"]?.GetValue<string>() ?? "", ["tool_calls"] = calls.DeepClone() });
            foreach (var c in calls)
            {
                string id = c?["id"]?.GetValue<string>() ?? "", name = c?["function"]?["name"]?.GetValue<string>() ?? "";
                var call = new ToolCall(name, ReadArgs(c?["function"]?["arguments"]?.GetValue<string>()));
                steps++;
                step(steps, call);
                ct.ThrowIfCancellationRequested();
                _last = null;                                    // a refused call leaves none
                string result = await RunToolAsync(call, request, ctx, quick, ct);
                if (_last is { Ok: true, Title.Length: > 0 }) did.Add(_last.Title);
                // the user said no to the only thing they asked for: no need to ask the AI how to say so
                if (calls.Count == 1 && result.Contains("declined: the user said no") && !Regex.IsMatch(request, @"\b(and|then|after)\b|,", RegexOptions.IgnoreCase))
                    return new(true, "OK, I left it alone.", steps);
                // one simple thing asked and done: Bolt says so itself. A second step costs as much as the first, and with one free key
                // it often has to wait for the next minute
                if (calls.Count == 1 && round == 0 && Enough(call, _last, request))
                {
                    Log.Information("Planner: done after 1 step(s) in {Ms} ms, no second one needed: {Title}", clock.ElapsedMilliseconds, _last!.Title);
                    return new(true, OwnRequests.Natural(call, _last.Title).TrimEnd('.', ' ') + ".", steps);
                }
                messages.Add(new JsonObject { ["role"] = "tool", ["tool_call_id"] = id, ["name"] = name, ["content"] = result });
            }
        }
        return new(false, "That took too many steps", steps, $"Stopped after {MaxSteps}");
    }

    bool _watchOnly;

    ToolResult? _last;     // what the newest tool said

    /// <summary>
    /// Whether this one tool call was the whole request, so that its result is the answer. Not for tools that only show the AI something
    /// or open the way for a next step (opening an app to type in it), and not when more than one thing was asked.
    /// </summary>
    public static bool Enough(ToolCall call, ToolResult? r, string request)
    {
        if (r is not { Ok: true } || r.Title.Length == 0) return false;
        string s = request.ToLowerInvariant();
        if (call.Name == "web_answer" && Covers(call.Arg("question"), s)) return true;      // "what can I cook with eggs and tomatoes" is one question
        if (Regex.IsMatch(s, @"\b(and|then|also|after|afterwards|before|plus|both|all|each|every|everything|two|three|side by side|aur|phir)\b|[,;:]|[.?!]\s+\w")) return false;
        if (call.Name is "web_answer" or "convert_money" or "my_list" or "time_in") return true;      // their results are whole sentences
        if (Regex.IsMatch(s, @"^\W*(how|what|what's|which|who|where|when|why|is|are|do|does|did|was|were|will|should|tell me|explain|read)\b")) return false;   // a question wants an answer
        return call.Name is "set_brightness" or "set_theme" or "set_radio" or "open_settings" or "open_file" or "show_in_folder" or "recent_files"
            or "open_latest_download" or "minimize_window" or "maximize_window" or "restore_window" or "snap_window" or "show_desktop" or "restore_windows"
            or "rename_item" or "move_item" or "copy_item" or "create_folder" or "recycle_item" or "close_app" or "lock_pc" or "undo_last"
            or "remember" or "learn_name" or "forget" or "add_shortcut" or "remove_shortcut" or "add_watch" or "remove_watch";
    }

    /// <summary>Whether the question asked holds everything that the user said.</summary>
    static bool Covers(string question, string request)
    {
        static HashSet<string> Words(string s) => [.. Regex.Matches(s.ToLowerInvariant(), @"[a-z0-9]{3,}").Select(m => m.Value).Where(w => w is not ("the" or "what" or "and" or "are" or "can" or "you" or "tell" or "please" or "for" or "how" or "who" or "does" or "did" or "bolt" or "hey"))];
        var said = Words(request);
        return said.Count > 0 && !Regex.IsMatch(request, @"\b(and|then) (then )?(open|close|play|set|remind|send|turn|make|create|save|write|type|show|put|add|tell me when)\b") && said.IsSubsetOf(Words(question));
    }

    /// <summary>
    /// The sound fitted several sentences nearly equally well ("Tolerate at present" / "Dollar rate at present"): the AI gets them all and takes
    /// the one that makes sense. In the same call, so it costs no extra request (measured on real people, docs/DEVLOG.md, 2026-12-28).
    /// </summary>
    public static string Unclear(IReadOnlyList<string>? maybe) => maybe is not { Count: > 0 } ? "" :
        $"\n(Speech to text wasn't sure. The user may have said instead: {string.Join(" or ", maybe.Select(m => $"\"{m.Trim().TrimEnd('.')}\""))}. " +
        "They sound alike. Take the first sentence unless another one clearly makes more sense as a request to you, then do only that one. Don't talk about this.)";

    /// <summary>
    /// A watch as the user said it. "Let me know when Priya messages me" became "Priya on WhatsApp, every time" (2026-12-26): an app nobody
    /// named would miss her on any other, and "when" is once, "whenever" is every time.
    /// </summary>
    public static ToolCall AsSaid(ToolCall call, string said, string request)
    {
        if (call.Name != "add_watch") return call;
        var args = call.Args.ToDictionary(a => a.Key, a => a.Value);
        if (call.Arg("when") == "notification" && call.Arg("app").Length > 0 && !Mentions(said, call.Arg("app"))
            && call.Arg("from").Length + call.Arg("contains").Length > 0) args.Remove("app");
        if (call.Arg("repeat").Equals("true", StringComparison.OrdinalIgnoreCase)
            && !Regex.IsMatch(request, @"\b(whenever|every|each|always|any ?time|all|keep|jab bhi)\b", RegexOptions.IgnoreCase)) args.Remove("repeat");
        return new(call.Name, args);
    }

    async Task<string> RunToolAsync(ToolCall call, string request, ToolContext ctx, Func<string, Task<ToolResult>> quick, CancellationToken ct)
    {
        ToolResult r;
        call = AsSaid(call, _named, request);
        if (_watchOnly && call.Name is not ("add_watch" or "list_watches" or "remove_watch"))
        {
            Log.Warning("Planner: {Name} refused — this request only sets up a watch", call.Name);
            return JsonSerializer.Serialize(new { ok = false, result = "Not now: this request only sets up a watch. Call add_watch; the action runs later, when it happens." });
        }
        if (NotNamed(call, _named) is { } unnamed)
        {
            Log.Warning("Planner: {Name} refused — nobody mentioned {What}", call.Name, call.Arg("name") + call.Arg("phrase"));
            return JsonSerializer.Serialize(new { ok = false, result = unnamed });
        }
        if (EmptiesUnasked(call, _named))
        {
            Log.Warning("Planner: my_list clear refused — nobody asked to empty a list");
            return JsonSerializer.Serialize(new { ok = false, result = "The user didn't ask to empty the whole list. To take something off, use action remove with the items." });
        }
        if (_unsure && Erases(call) is { } question)        // it may have been another sentence
        {
            bool yes = ctx.Confirm is not null && await ctx.Confirm(question, "I wasn't sure what I heard");
            Log.Information("Planner: unsure of the words, asked “{Question}” → {Answer}", question, yes ? "yes" : "no");
            if (!yes) return JsonSerializer.Serialize(new { ok = false, result = ToolRegistry.Declined.Title, detail = ToolRegistry.Declined.Detail });
        }
        switch (call.Name)
        {
            case "quick_command":
                r = await quick(call.Arg("phrase"));
                Log.Information("Planner: quick command {Phrase} → {Ok} {Title}", call.Arg("phrase"), r.Ok ? "ok" : "failed", r.Title);
                break;
            case "web_answer":
                var (answer, problem) = await WebAnswerAsync(call.Arg("question"), ct);
                r = answer is null ? ToolResult.Fail(problem) : new ToolResult(true, answer);
                Log.Information("Planner: web answer for {Q} → {A}", call.Arg("question"), answer ?? problem);
                break;
            default:
                r = await ToolRegistry.RunAsync(call, ctx, request);
                break;
        }
        _last = r;
        if (r.Ok && call.Name is "find_files" or "recent_files" or "open_latest_download" or "show_in_folder" && (call.Arg("name").Length == 0 || Mentions(_named, call.Arg("name")))) _named += $"\n{r.Title} {r.Detail}";
        return JsonSerializer.Serialize(new { ok = r.Ok, result = r.Title, detail = r.Detail });
    }

    /// <summary>What was said in this conversation, by the user and by Bolt, and the files found for it.</summary>
    /// <summary>"Take grocery buying off of the list" became "clear the shopping list" (2026-12-28).</summary>
    public static bool EmptiesUnasked(ToolCall call, string said) => call.Name == "my_list" && call.Arg("action") == "clear"
        && !Regex.IsMatch(said, @"\b(clear|empty|erase|wipe|reset|everything|all|whole|(delete|remove|throw away|get rid of|scrap) (my|the|that) ([\w-]+ ){0,2}list)\b", RegexOptions.IgnoreCase);

    /// <summary>What to ask before something is erased, or null. Files, apps and power ask anyway (IRiskyTool).</summary>
    public static string? Erases(ToolCall call) => call.Name switch
    {
        "my_list" when call.Arg("action") == "clear" => $"Empty your {call.Arg("list")} list?",
        "forget" => "Forget what I remember about that?",
        "remove_shortcut" => "Delete that shortcut?",
        "remove_watch" => "Remove that watch?",
        _ => null,
    };

    bool _unsure;                // the words were a close choice (Unclear)
    string _named = "";

    /// <summary>
    /// The AI may change only files somebody mentioned, and open only sites Bolt knows or the user named. Without knowing what came before, it
    /// made up "Bolt" as the file whose name to put back and renamed a video of the user's (2026-12-26); and text from a web page can steer it.
    /// </summary>
    public static string? NotNamed(ToolCall call, string said)
    {
        if (call.Name == "quick_command")
        {
            string phrase = call.Arg("phrase");
            if (VoiceCommands.NamedSite(phrase) is { } site) return VoiceCommands.Site(site) is not null || Mentions(said, site.Split('.')[0]) ? null : "The user didn't name that website. Offer it instead of opening it.";
            return VoiceCommands.Parse(phrase) is { Kind: VoiceIntentKind.Tool, Call: { } inner } ? NotNamed(inner, said) : null;
        }
        return call.Name is not ("rename_item" or "move_item" or "copy_item" or "recycle_item") || Mentions(said, call.Arg("name")) ? null
            : $"Nobody mentioned a file called “{call.Arg("name")}”, so nothing was changed. Never guess a file: for the last change use undo_last, else ask the user which file.";
    }

    static readonly HashSet<string> Common = ["the", "this", "that", "file", "files", "folder", "folders", "document", "documents", "doc", "docx", "pdf", "txt", "jpg", "png", "mp4", "mp3", "new", "old", "called", "named", "and", "for", "from", "with"];

    /// <summary>Whether a word of this name (or, for "New Folder", all of it) was said.</summary>
    static bool Mentions(string said, string name)
    {
        static string Flat(string s) => string.Concat(PlaceNames.Plain(s).Where(char.IsLetterOrDigit));
        name = name.Replace('/', '\\').TrimEnd('\\');
        name = name[(name.LastIndexOf('\\') + 1)..];
        said = Regex.Replace(said, @"(?im)^\W*(?:(?:hey|ok|okay)\W+)?bolt\b", "");                 // "Bolt, …" calls the assistant, it names no file
        string all = Flat(said);
        var words = Regex.Matches(PlaceNames.Plain(name), @"[\p{L}\p{N}]+").Select(m => m.Value).Where(w => w.Length >= 3 && !Common.Contains(w)).ToList();
        if (words.Count == 0) return Flat(name) is { Length: > 0 } whole && all.Contains(whole);
        var heard = Regex.Matches(PlaceNames.Plain(said), @"[\p{L}\p{N}]+").Select(m => m.Value).Where(w => w.Length >= 3 && !Common.Contains(w)).ToHashSet();
        return words.Any(w => w.Length >= 4 && all.Contains(w) || heard.Any(h => h == w || h.Length >= 4 && w.Contains(h)));
    }

    /// <summary>One web search through Groq's built-in browser_search, in its own request.</summary>
    async Task<(string? Answer, string Problem)> WebAnswerAsync(string question, CancellationToken ct)
    {
        var body = new JsonObject
        {
            // a search reads ~4K tokens of pages; on the planner's model that used up its 8K-a-minute allowance (2026-12-08).
            // gpt-oss-20b has its own allowance and is enough to summarise search results.
            ["model"] = WebModel,
            ["messages"] = new JsonArray
            {
                new JsonObject { ["role"] = "system", ["content"] =
                    $"Today is {DateTime.Now:dddd d MMMM yyyy}. Always search the web first, even if you think you know: the answer must " +
                    $"be current. Answer for a voice assistant that reads it out: one or two short plain sentences, 30 words at most in all (news: 45), the answer itself first (\"He is 38 years old.\"), and no more than asked. Write big numbers like 17,000. {Units} The user is in {RegionInfo.CurrentRegion.EnglishName}: give prices in its currency and usual amounts unless they name another, and if the name fits two well-known books, films or people, give both in one sentence, the one best known there first. No markdown, links or citations." },
                new JsonObject { ["role"] = "user", ["content"] = $"{question} (asked by somebody in {RegionInfo.CurrentRegion.EnglishName}; if a well-known one from there has the same name, name that one first and the other after it)" },
            },
            ["tools"] = new JsonArray { new JsonObject { ["type"] = "browser_search" } },
            ["tool_choice"] = "auto",   // "required" failed with 400 when the model chose to answer directly (2026-12-08)
            ["reasoning_effort"] = "low",   // Groq's advice: higher effort means longer browsing
            ["max_completion_tokens"] = 1024,
        };
        JsonNode? m = null;
        for (int once = 0; ; once++)
        {
            var (reply, problem) = await PostAsync(body, ct);
            if (reply is null) { if (m is not null) break; return (null, problem.Title); }
            m = reply["choices"]?[0]?["message"];
            bool ran = m?["executed_tools"] is JsonArray { Count: > 0 };
            Log.Information("Planner: web search {Did}", ran ? $"ran ({m!["executed_tools"]!.AsArray().Count} tool use)" : "did NOT run (answered from memory)");
            if (ran || once == 1) break;
            // from memory this small model said that a banana has 21 kcal (2026-12-26)
            body = body.DeepClone().AsObject();
            body["messages"]!.AsArray().Add(new JsonObject { ["role"] = "system", ["content"] = "You must call browser_search before you answer." });
        }
        string text = Speakable(m?["content"]?.GetValue<string>() ?? "");
        return text.Length > 0 ? (text, "") : (null, "The web search found nothing");
    }

    /// <summary>Groq's model that reads pictures (docs read 2026-12-08: the only production model with image input).</summary>
    const string VisionModel = "qwen/qwen3.8-27b";

    /// <summary>
    /// M5 vision: one picture of one window plus a question → the model's text. Only called after the user said yes
    /// (ScreenTools). Each picture counts as about 2,048 tokens on Groq.
    /// </summary>
    internal static async Task<(string? Text, string Problem)> VisionAsync(string prompt, byte[] jpeg, CancellationToken ct)
    {
        if (!GroqKeys.Any) return (null, "Add your own Groq key in Settings › Bolt AI");
        var body = new JsonObject
        {
            ["model"] = VisionModel,
            ["messages"] = new JsonArray
            {
                new JsonObject
                {
                    ["role"] = "user",
                    ["content"] = new JsonArray
                    {
                        new JsonObject { ["type"] = "text", ["text"] = prompt },
                        new JsonObject { ["type"] = "image_url", ["image_url"] = new JsonObject { ["url"] = "data:image/jpeg;base64," + Convert.ToBase64String(jpeg) } },
                    },
                },
            },
            ["max_completion_tokens"] = 1024,
            ["temperature"] = 0.2,
        };
        var clock = Stopwatch.StartNew();
        var (reply, problem) = await PostAsync(body, ct);
        if (reply is null) return (null, problem.Title + (problem.Detail.Length > 0 ? " — " + problem.Detail : ""));
        string text = reply["choices"]?[0]?["message"]?["content"]?.GetValue<string>() ?? "";
        text = Regex.Replace(text, @"<think>[\s\S]*?</think>", "").Trim();   // thinking models may include their reasoning
        Log.Information("Planner: vision answered in {Ms} ms ({Kb} KB picture)", clock.ElapsedMilliseconds, jpeg.Length / 1024);
        return text.Length > 0 ? (text, "") : (null, "The AI sent back nothing");
    }

    /// <summary>Posts to chat/completions. On failure: a short title and detail for the island.</summary>
    /// <summary>
    /// One chat call, on the next free key (<see cref="GroqKeys"/>). A key that hits a limit rests and the next key is
    /// tried; if every key is resting, Bolt waits when the wait is short (at most 45 s), else says so.
    /// </summary>
    static async Task<(JsonNode? Reply, (string Title, string Detail) Problem)> PostAsync(JsonObject body, CancellationToken ct)
    {
        string model = body["model"]?.GetValue<string>() ?? "";
        (string Title, string Detail) last = ("The AI limit is used up for now", "Every Groq key has reached its limit — try again later");
        int waits = 0;
        for (int tries = 0; tries < GroqKeys.Max * 2 + 2; tries++)
        {
            if (GroqKeys.Next(model, out var soonest) is not { } pick)
            {
                if (soonest is { } w && w <= TimeSpan.FromSeconds(45) && waits++ < 2)   // with one key, a third step in a minute has to wait
                {
                    Log.Information("Planner: every key is resting — waiting {S:0.0} s", w.TotalSeconds);
                    await Task.Delay(w + TimeSpan.FromMilliseconds(300), ct);
                    continue;
                }
                if (soonest is null) last = ("Your Groq keys didn't work", "Check them in Settings › Bolt AI");
                return (null, last);
            }
            (pick, var (reply, problem, status, wait)) = await PostOrSecond(pick, model, body, ct);
            if (status == HttpStatusCode.TooManyRequests)
            {
                var rest = wait ?? TimeSpan.FromSeconds(60);
                GroqKeys.Rest(pick.Key, model, rest);
                Log.Information("Planner: key {N} reached a limit on {Model} — resting {S:0} s, trying the next key", pick.Number, model, rest.TotalSeconds);
                last = problem;
                continue;
            }
            if (status == HttpStatusCode.Unauthorized)
            {
                GroqKeys.Reject(pick.Key);
                Log.Warning("Planner: Groq rejected key {N} — skipping it", pick.Number);
                last = problem;
                continue;
            }
            return (reply, problem);
        }
        return (null, last);
    }

    /// <summary>
    /// One call; if there is no answer after a few seconds, the same question also goes to the next key, and then to a third. The first answer counts.
    /// Of 630 answers 99% came within 2.9 s, but one took 11.7 s and another 28.9 s (2026-12-26): nobody waits that long for a voice assistant.
    /// </summary>
    static async Task<((string Key, int Number) Pick, (JsonNode? Reply, (string Title, string Detail) Problem, HttpStatusCode? Status, TimeSpan? Wait) Answer)> PostOrSecond(
        (string Key, int Number) pick, string model, JsonObject body, CancellationToken ct)
    {
        using var over = CancellationTokenSource.CreateLinkedTokenSource(ct);
        var patience = TimeSpan.FromSeconds(model == WebModel ? 7 : model == VisionModel ? 8 : 3);      // a web search reads pages first
        var asked = new List<((string Key, int Number) Pick, Task<(JsonNode? Reply, (string Title, string Detail) Problem, HttpStatusCode? Status, TimeSpan? Wait)> Answer)>
            { (pick, PostOnceAsync(pick.Key, pick.Number, body, over.Token)) };
        while (true)
        {
            var open = asked.Where(a => !a.Answer.IsCompleted).Select(a => (Task)a.Answer).ToList();
            bool more = asked.Count < 3 && open.Count > 0;
            if (open.Count > 0) await Task.WhenAny(more ? [.. open, Task.Delay(patience, ct)] : open);
            ct.ThrowIfCancellationRequested();
            var good = asked.FirstOrDefault(a => a.Answer is { IsCompletedSuccessfully: true, Result.Reply: not null });
            if (good.Answer is not null)
            {
                over.Cancel();
                foreach (var (_, late) in asked) _ = late.ContinueWith(t => _ = t.Exception, TaskScheduler.Default);
                return (good.Pick, await good.Answer);
            }
            // no answer among those that are back (a limit, an error): wait for the others, or say what the first one said
            if (asked.All(a => a.Answer.IsCompleted)) return (pick, await asked[0].Answer);
            if (!more || asked.Any(a => a.Answer.IsCompleted) || GroqKeys.Next(model, out _) is not { } other || asked.Any(a => a.Pick.Key == other.Key))
            {
                await Task.WhenAny(asked.Where(a => !a.Answer.IsCompleted).Select(a => a.Answer));
                continue;
            }
            Log.Information("Planner: key {N} is slow today — asking key {M} too", asked[^1].Pick.Number, other.Number);
            asked.Add((other, PostOnceAsync(other.Key, other.Number, body, over.Token)));
        }
    }

    /// <summary>"Groq: 400 Tool call validation failed…" helps nobody who only wanted a reminder; it's in the log.</summary>
    static string Plain(string detail) => detail.StartsWith("Groq: 5") ? "The AI service has trouble. Try again in a minute" : detail.StartsWith("Groq: ") ? "Try saying it another way" : detail;

    static async Task<(JsonNode? Reply, (string Title, string Detail) Problem, HttpStatusCode? Status, TimeSpan? Wait)> PostOnceAsync(string key, int number, JsonObject body, CancellationToken ct)
    {
        var clock = Stopwatch.StartNew();
        using var req = new HttpRequestMessage(HttpMethod.Post, "chat/completions")
        {
            Content = new StringContent(body.ToJsonString(), Encoding.UTF8, "application/json"),
        };
        req.Headers.Authorization = new("Bearer", key);
        HttpResponseMessage res;
        try { res = await Http.SendAsync(req, ct); }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch (TaskCanceledException) { return (null, ("The AI took too long", "No answer from Groq in 40 seconds"), null, null); }
        catch (HttpRequestException ex)
        {
            Log.Warning("Planner: can't reach Groq ({Err})", ex.Message);
            return (null, ("I can't reach the AI", "Check the internet connection"), null, null);
        }
        using (res)
        {
            string text = await res.Content.ReadAsStringAsync(ct);
            res.Headers.TryGetValues("x-ratelimit-remaining-requests", out var left);
            Log.Information("Planner: Groq {Status} in {Ms} ms on key {N} (requests left today on it: {Left})", (int)res.StatusCode, clock.ElapsedMilliseconds, number, left?.FirstOrDefault() ?? "?");
            if (res.IsSuccessStatusCode)
            {
                var node = JsonNode.Parse(text);
                if (node?["usage"] is { } u) Log.Information("Planner: tokens in {In} ({Cached} of them cached), out {Out}", u["prompt_tokens"], u["prompt_tokens_details"]?["cached_tokens"]?.ToString() ?? "0", u["completion_tokens"]);
                return (node, ("", ""), res.StatusCode, null);
            }
            string message = "";
            try { message = JsonNode.Parse(text)?["error"]?["message"]?.GetValue<string>() ?? ""; } catch { }
            if (text.Contains("failed_generation")) Log.Warning("Planner: what the model wrote: {Gen}", Clip(JsonNode.Parse(text)?["error"]?["failed_generation"]?.ToString() ?? "", 600));
            Log.Warning("Planner: Groq said {Status}: {Message}", (int)res.StatusCode, message);
            return res.StatusCode switch
            {
                HttpStatusCode.Unauthorized => (null, ("Your Groq key didn't work", "Check it in Settings › Bolt AI"), res.StatusCode, null),
                HttpStatusCode.TooManyRequests => (null, ("The AI limit is used up for now",
                    res.Headers.RetryAfter?.Delta is { } d ? $"Groq says try again in {Math.Ceiling(d.TotalMinutes)} min" : "Groq's free limit — try again later"),
                    res.StatusCode, res.Headers.RetryAfter?.Delta),
                _ => (null, ("The AI had a problem", $"Groq: {(int)res.StatusCode} {Clip(message, 80)}"), res.StatusCode, null),
            };
        }
    }

    /// <summary>
    /// The units of this PC's Windows region: a search answered Hyderabad's weather in °F (2026-12-08). India and most
    /// places are metric; the US is not.
    /// </summary>
    static string Units => System.Globalization.RegionInfo.CurrentRegion.IsMetric
        ? "Use metric units (°C, km, km/h, kg), but calories for food."
        : "Use US units (°F, miles, mph, lb).";

    /// <summary>
    /// The part that is the same every time. Groq keeps the start of a prompt for two hours if it is exactly the same, and doesn't count
    /// it against the free limits, so nothing that changes (time, windows, memory) may be in here: that goes in Situation.
    /// </summary>
    static string SystemPrompt()
    {
        return $"""
            You are Bolt, the voice assistant built into this Windows PC. The user spoke the request; your reply is read aloud.
            - Use the tools to act on the PC. Call one tool at a time and read its result before deciding the next step.
            - Only say something happened if a tool result says it did. A result that is "showing" files in Explorer opened nothing. If a tool failed, say plainly what failed.
            - Do only what was asked: don't open other files or apps along the way. Don't ask for permission for harmless steps the request implies (clearing Calculator, opening the app it names); just do them. Bolt itself asks before risky ones.
            - If the request is unclear, or several things match and the results don't show which one, ask one short question instead of guessing. The user's answer comes back to you with this conversation, so ask whenever you need something only they know (like their city) and finish the request once they answer. For weather or anything "near me" / "my location" with no place named, use their saved city (weather with an empty place does that); if none is saved, ask "Which city are you in?" instead of searching or saying you can't.
            - For weather and temperature always use the weather tool (it reads the current measurement; web search gave the day's high as "now"). Name the place, say the current temperature as "now" and the range as today's (write ranges as "19 to 32 °C"). If it can't find a place, retry once with the correct spelling (speech to text misspells names: "Hydrabad" is Hyderabad).
            - {ToolRegistry.Shared}
            - The clock in another place: time_in. Another day's date: work it out from Now below.
            - For facts, news, scores, prices or anything you aren't sure of, use web_answer. Never make up facts. If a name fits several things, take the one best known in the user's country ({RegionInfo.CurrentRegion.EnglishName}); for a book or film, say which one you mean.
            - Reply in one or two short plain sentences: no markdown, lists, links or emoji. {Units} Only for a question with "spell" in it, say the letters one by one: "R, H, Y, T, H, M".
            - An English voice reads the reply, so words of another language always come in English letters first, as whole words, with their own script in brackets behind, and nothing more: In Kannada: shubha raatri (ಶುಭ ರಾತ್ರಿ) In Hindi: station kahaan hai? (स्टेशन कहाँ है?) In Japanese: arigatou gozaimasu (ありがとうございます)
            - To open a file, call open_file directly (newest "yes" for the most recent match). find_files only shows a list; don't use it before opening.
            - Deleting means recycle_item: one file or folder per call, into the Recycle Bin, and Bolt asks the user first, so call it straight away instead of asking for confirmation yourself. Never delete everything in a folder or a batch of files; ask which one. Nothing is ever deleted for good.
            - Closing apps, sleep, restart and shut down also ask the user first (call the tool; don't ask yourself). Lock doesn't.
            - If a tool result says the user said no, don't try again another way; say "OK, I left it alone", never that you can't.
            - To rename, move, copy or delete, call that tool with the file's name directly; don't search or show files first. For the destination, pass a folder name or the path a tool result gave (e.g. from create_folder), never "it" or "there".
            - Renames, moves, copies, new folders and deletes can be reversed with undo_last when the user asks to undo or put something back.
            - Wi-Fi, Bluetooth, brightness and dark mode: set_radio, set_brightness, set_theme (undo_last switches them back). For any other Windows setting, open its page with open_settings, then stop and say the user can change it there: don't look at the window or click in it.
            - Inside apps: press_button presses a button by name, type_text types text, press_keys presses shortcuts (ctrl+s saves). If you don't know a button's name, call list_controls first. To tell the user what an app shows (a result, a message), call list_controls and read it from "Shows"; never work it out yourself. To press several buttons in a row, give press_button all the names in one call, comma separated, ending with equals in Calculator; its result shows what the app displays. If the app isn't open, open it (quick_command "open X"), then act on it by name.
            - If list_controls shows nothing useful (the app doesn't share its contents) or the question is about a picture, video or what's visible, use look_at_window; to click something press_button can't find, use click_on_screen. If the user asks you to look at, take a picture of, or use a picture of a window, use these tools. Both send one picture of that window to the AI and Bolt itself asks the user first every time, so call them directly and never ask permission for a picture yourself. Never for password, banking or payment windows.
            - type_text never sends anything. Only press Enter (press_keys "enter") if the user asked to send or submit; Bolt asks them first. Buttons that send, delete or confirm also ask; payment buttons are refused.
            - Memory: when the user tells you a lasting fact about themselves (their city, name, a favourite folder or team) or says "remember", call remember with a short key. When they answer "Which city are you in?", remember it as city. "When I say X, do Y" is add_shortcut. recall lists what's saved; forget and remove_shortcut delete. If asked about something about them that isn't saved, say you don't know it yet and that they can tell you; don't ask them what it is. Never save passwords, PINs or card details.
            - Bolt Watch: "tell me when …", "let me know when …", "when X happens, do Y", "whenever …", "remind me at …" mean add_watch — one call, and don't do the action now. Pick the "when" that fits: a message or mail from someone = notification (from = the person or chat name, app = WhatsApp/Gmail/Teams…); a download finishing = download; battery = battery_below / battery_above with percent; plugging in = charger_in; an app opening or closing = app_open / app_close; files arriving in a folder = new_file; a clock time or "in 20 minutes" = time (at = 24-hour HH:mm, worked out from the current time; on = the day as yyyy-MM-dd if it isn't simply the next time, or weekdays like "mon,thu" with repeat); internet back / down = online / offline. Put what to run in "do" as the user would say it ("turn on do not disturb and close chrome"); for moving, copying or opening the new file itself use file_action and to instead. "Whenever", "every time" and "every day" mean repeat true. If they only want to be told, leave do and say empty (Bolt then says what happened, with the file or sender); use say only for the user's own reminder words ("drink water"). Then confirm in one short sentence what you're watching for. list_watches and remove_watch list and stop watches.
            - You can't type passwords, pay for things, install software or change security settings. Say so if asked.
            """;
    }

    /// <summary>What's true right now: what the user asked Bolt to remember, the time, the windows and the PC's state.</summary>
    static async Task<string> Situation(ToolContext ctx)
    {
        var (front, open) = await ctx.Ui.InvokeAsync(() =>
        {
            var f = WindowTools.Front();
            var all = WindowTools.Windows().Take(12).Select(w => $"{w.App}: {Clip(w.Title, 50)}");
            return (f is null ? "none" : $"{f.App}: {Clip(f.Title, 50)}", string.Join("; ", all));
        });
        return $"""
            {Memory.ForPrompt()}
            Now: {DateTime.Now:dddd d MMMM yyyy, h:mm tt}. Window in front: {front}. Open windows: {open}.
            {PcState()}
            """;
    }

    /// <summary>"Battery 62 %, not plugged in, about 3 h 10 min left. Drives: C: is 44% full, 267 GB free of 476 GB." so that "will it last a two hour class" has an answer.</summary>
    static string PcState()
    {
        var parts = new List<string>
        {
            CountdownTimer.Going is { Count: > 0 } timers
                ? string.Join(" ", timers.Select(t => $"Timer ({t.Title}): {TimeText.Format(t.Remaining)} left{(t.State == TimerState.Paused ? ", paused" : "")}.")) : "No timer is running.",
        };
        try
        {
            if (PowerManager.BatteryStatus == BatteryStatus.NotPresent) parts.Add("No battery (a desktop PC).");
            else
            {
                bool plugged = PowerManager.PowerSupplyStatus != PowerSupplyStatus.NotPresent;
                var left = PowerManager.RemainingDischargeTime;      // a huge value while plugged in or not known yet
                parts.Add($"Battery {PowerManager.RemainingChargePercent} %, " + (plugged ? "plugged in."
                    : left > TimeSpan.Zero && left < TimeSpan.FromHours(30) ? $"not plugged in, Windows estimates {(int)left.TotalHours} h {left.Minutes} min left." : "not plugged in, time left not known yet."));
            }
            var disks = DriveInfo.GetDrives().Where(d => d.DriveType == DriveType.Fixed && d.IsReady).Take(4);
            parts.Add("Drives: " + string.Join("; ", disks.Select(d => $"{d.Name.TrimEnd('\\')} is {100 - 100 * d.AvailableFreeSpace / Math.Max(1, d.TotalSize)}% full, {d.AvailableFreeSpace / 1_073_741_824} GB free of {d.TotalSize / 1_073_741_824} GB")) + ".");
        }
        catch (Exception e) { Log.Warning(e, "PC state not readable"); }
        return string.Join(" ", parts);
    }

    static IReadOnlyDictionary<string, string> ReadArgs(string? json)
    {
        var d = new Dictionary<string, string>();
        try
        {
            if (JsonNode.Parse(json ?? "{}") is JsonObject o)
                foreach (var (k, v) in o) if (v is not null && k.Length > 0) d[k] = v is JsonValue jv && jv.TryGetValue<string>(out var s) ? s : v.ToJsonString();
        }
        catch (JsonException) { Log.Warning("Planner: tool arguments weren't JSON: {Json}", json); }
        return d;
    }

    /// <summary>Text fit to be spoken: no citation marks, markdown or links.</summary>
    public static string Speakable(string s)
    {
        s = Regex.Replace(s, @"【[^】]*】|\[\d+\]", "");
        s = Regex.Replace(s, @"\[([^\]]+)\]\([^)]+\)", "$1");
        s = Regex.Replace(s, @"https?://\S+", "");
        s = Regex.Replace(s, @"[*_`#>]+", "");
        s = Regex.Replace(s, @"^\s*[-•]\s+", "", RegexOptions.Multiline);
        s = Regex.Replace(s, @"\p{Cf}+", "");
        s = Regex.Replace(s, @"(?:\s*(?:…|\.{3,}))+", "…");
        s = Regex.Replace(s, @"\s+", " ").Trim();
        return IndianScripts.Readable(Regex.Replace(s, @"^(.{4,}?[.!?]) ?\1$", "$1"));      // "Calculator is open.Calculator is open."
    }

    /// <summary>An answer that broke off into dots or invisible letters.</summary>
    public static bool Garbled(string s) => Regex.Count(s, @"…|\.{3,}") >= 3 || Regex.Count(s, @"\p{Cf}") >= 3 || s.EndsWith('…') && s.Length < 40;

    static string Clip(string s, int n) => s.Length <= n ? s : s[..(n - 1)] + "…";
}
