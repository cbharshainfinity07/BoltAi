using Bolt.Shell.Core;

namespace Bolt.Shell.Tools;

/// <summary>M5: remembering facts about the user and voice shortcuts (Core/Memory.cs). All local and encrypted.</summary>
public static class MemoryTools
{
    public static IEnumerable<ITool> All() => [new Remember(), new LearnName(), new Forget(), new Recall(), new AddShortcut(), new RemoveShortcut()];

    static ToolResult NoSecrets => ToolResult.Fail("I don't keep passwords, PINs or card details", "Nothing was saved");

    sealed class Remember : ITool
    {
        public string Name => "remember";
        public string Description => "Save one fact about the user for next time, as a short key and a value (\"city\" = \"Hyderabad\", \"work folder\" = \"D:\\work\"). Replaces the old value of that key.";
        public IReadOnlyList<ToolParam> Params => [new("key", "Short name, e.g. \"city\", \"name\", \"favourite team\"", Required: true), new("value", "The value", Required: true)];
        public Risk RiskOf(ToolCall c) => Risk.Change;

        public Task<ToolResult> RunAsync(ToolCall c, ToolContext ctx)
        {
            var (ok, old, why) = Memory.Remember(c.Arg("key"), c.Arg("value"));
            if (!ok) return Task.FromResult(why == "secret" ? NoSecrets : ToolResult.Fail("Couldn't remember that", why));
            string key = Memory.KeyOf(c.Arg("key"));
            UndoStack.Push($"remember {key}", () => Task.FromResult(old is null
                ? (Memory.Forget(key) is not null ? new ToolResult(true, $"Forgot your {key}") : ToolResult.Fail("Nothing to undo"))
                : (Memory.Remember(key, old).Ok ? new ToolResult(true, $"Your {key} is {old} again") : ToolResult.Fail("Couldn't undo"))));
            return Task.FromResult(new ToolResult(true, $"I'll remember your {key}", old is null ? c.Arg("value") : $"{c.Arg("value")} (was {old})"));
        }
    }

    sealed class LearnName : ITool
    {
        public string Name => "learn_name";
        public string Description => "Teach Bolt's hearing a person's name it gets wrong, so it writes the name right from now on.";
        public IReadOnlyList<ToolParam> Params => [new("name", "Just the name, spelled right, e.g. \"Sahaj\"", Required: true)];
        public Risk RiskOf(ToolCall c) => Risk.Change;

        public Task<ToolResult> RunAsync(ToolCall c, ToolContext ctx)
        {
            string name = c.Arg("name");
            var (ok, why) = Memory.AddNames(name);
            if (!ok) return Task.FromResult(why == "secret" ? NoSecrets : ToolResult.Fail("Couldn't learn that name", why));
            UndoStack.Push($"learn the name {name}", () => Task.FromResult(Memory.RemoveName(name) is not null ? new ToolResult(true, $"Forgot the name {name}") : ToolResult.Fail("Nothing to undo")));
            return Task.FromResult(new ToolResult(true, $"I'll listen for {name}", $"Spelled wrong? Say \"learn the name\" and spell it, or type it in Settings › Memory"));
        }
    }

    sealed class Forget : ITool
    {
        public string Name => "forget";
        public string Description => "Delete one saved fact about the user by its key.";
        public IReadOnlyList<ToolParam> Params => [new("key", "The fact's key, e.g. \"city\"", Required: true)];
        public Risk RiskOf(ToolCall c) => Risk.Change;

        public Task<ToolResult> RunAsync(ToolCall c, ToolContext ctx)
        {
            if (c.Arg("key").StartsWith("name ", StringComparison.OrdinalIgnoreCase))
            {
                string name = c.Arg("key")[5..];
                if (Memory.RemoveName(name) is not { } gone) return Task.FromResult(ToolResult.Fail($"I was never taught the name “{name}”"));
                UndoStack.Push($"forget the name {gone}", () => Task.FromResult(Memory.AddNames(gone).Ok ? new ToolResult(true, $"I'll listen for {gone} again") : ToolResult.Fail("Couldn't undo")));
                return Task.FromResult(new ToolResult(true, $"Forgot the name {gone}"));
            }
            if (Memory.Forget(c.Arg("key")) is not { } f)
                return Task.FromResult(ToolResult.Fail($"I don't have anything saved about “{c.Arg("key")}”"));
            UndoStack.Push($"forget {f.Key}", () => Task.FromResult(Memory.Remember(f.Key, f.Value).Ok
                ? new ToolResult(true, $"I remember your {f.Key} again") : ToolResult.Fail("Couldn't undo")));
            return Task.FromResult(new ToolResult(true, $"Forgot your {f.Key}"));
        }
    }

    sealed class Recall : ITool
    {
        public string Name => "recall";
        public string Description => "List everything saved about the user and their voice shortcuts.";
        public IReadOnlyList<ToolParam> Params => [];
        public Risk RiskOf(ToolCall c) => Risk.Safe;

        public Task<ToolResult> RunAsync(ToolCall c, ToolContext ctx)
        {
            var facts = Memory.Facts();
            var cuts = Memory.Shortcuts();
            if (facts.Count == 0 && cuts.Count == 0)
                return Task.FromResult(new ToolResult(true, "I haven't saved anything yet", "Say \"remember my city is …\""));
            string detail = string.Join(" · ", facts.Select(f => Messages.IsPrivate(f) ? $"{f.Key}: saved" : $"{f.Key}: {f.Value}").Concat(cuts.Select(s => $"“{s.Phrase}” → {s.Does}")));
            return Task.FromResult(new ToolResult(true, $"{facts.Count} {(facts.Count == 1 ? "thing" : "things")} and {cuts.Count} {(cuts.Count == 1 ? "shortcut" : "shortcuts")} saved", detail));
        }
    }

    sealed class AddShortcut : ITool
    {
        public string Name => "add_shortcut";
        public string Description => "Save a voice shortcut: when the user later says the phrase alone, Bolt does the request instead (\"work mode\" = \"open VS Code and Chrome\").";
        public IReadOnlyList<ToolParam> Params =>
        [
            new("phrase", "What the user will say, e.g. \"work mode\"", Required: true),
            new("does", "The full request it stands for, in the user's words, e.g. \"open VS Code and Chrome\"", Required: true),
        ];
        public Risk RiskOf(ToolCall c) => Risk.Change;

        public Task<ToolResult> RunAsync(ToolCall c, ToolContext ctx)
        {
            var (ok, old, why) = Memory.AddShortcut(c.Arg("phrase"), c.Arg("does"));
            if (!ok) return Task.FromResult(why == "secret" ? NoSecrets : ToolResult.Fail("Couldn't save that shortcut", why));
            string phrase = VoiceCommands.Normalise(c.Arg("phrase"));
            UndoStack.Push($"shortcut {phrase}", () => Task.FromResult(old is null
                ? (Memory.RemoveShortcut(phrase) is not null ? new ToolResult(true, $"Removed “{phrase}”") : ToolResult.Fail("Nothing to undo"))
                : (Memory.AddShortcut(phrase, old).Ok ? new ToolResult(true, $"“{phrase}” is back to: {old}") : ToolResult.Fail("Couldn't undo"))));
            return Task.FromResult(new ToolResult(true, $"Saved “{phrase}”", c.Arg("does")));
        }
    }

    sealed class RemoveShortcut : ITool
    {
        public string Name => "remove_shortcut";
        public string Description => "Delete a saved voice shortcut by its phrase.";
        public IReadOnlyList<ToolParam> Params => [new("phrase", "The shortcut's phrase", Required: true)];
        public Risk RiskOf(ToolCall c) => Risk.Change;

        public Task<ToolResult> RunAsync(ToolCall c, ToolContext ctx)
        {
            if (Memory.RemoveShortcut(c.Arg("phrase")) is not { } s)
                return Task.FromResult(ToolResult.Fail($"No shortcut called “{c.Arg("phrase")}”"));
            UndoStack.Push($"remove shortcut {s.Phrase}", () => Task.FromResult(Memory.AddShortcut(s.Phrase, s.Does).Ok
                ? new ToolResult(true, $"“{s.Phrase}” is back") : ToolResult.Fail("Couldn't undo")));
            return Task.FromResult(new ToolResult(true, $"Removed “{s.Phrase}”", s.Does));
        }
    }
}
