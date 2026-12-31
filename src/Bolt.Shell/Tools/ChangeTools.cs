using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Security.Principal;
using System.Text;
using System.Text.RegularExpressions;
using Serilog;

namespace Bolt.Shell.Tools;

/// <summary>
/// M3: tools that change things. Rename, move, copy and new folder run straight away (Risk.Change) and "undo" reverses
/// them. Recycle Bin, closing apps, sleep, restart and shut down ask first (Risk.Risky, see IRiskyTool). Nothing is
/// ever deleted permanently, one item at a time only, and Windows, program and app-data folders are never touched.
/// </summary>
public static class ChangeTools
{
    public static IEnumerable<ITool> All() =>
    [
        new RenameItem(), new MoveItem(copy: false), new MoveItem(copy: true), new CreateFolder(), new RecycleItem(),
        new CloseApp(), new LockPc(),
        new Power("sleep_pc", "Put the PC to sleep. Bolt asks the user first.", "Put the PC to sleep?", "", "Going to sleep"),
        new Power("restart_pc", "Restart the PC. Bolt asks the user first; apps may ask to save.", "Restart the PC?", "Save your work first — apps may ask to save", "Restarting"),
        new Power("shut_down_pc", "Shut down the PC. Bolt asks the user first; apps may ask to save.", "Shut down the PC?", "Save your work first — apps may ask to save", "Shutting down"),
        new UndoLast(),
    ];

    /// <summary>Dev tests (SettingsStore.Testing) set this: sleep, restart, shut down and lock are logged, not done.</summary>
    public static volatile bool DryRunPower;
    /// <summary>What Bolt says about it: never that something was done when it wasn't.</summary>
    public static ToolResult Pretended(string doing) => new(true, doing + ", but only as a test", "Test mode is on: not really done");

    static readonly ToolParam ItemParam = new("name", "Words from the file or folder name, or its full path. One item only, never \"all\" or \"everything\"", Required: true);
    static readonly ToolParam KindParam = new("kind", "Type of file, only if the user said one; leave it out otherwise", Choices: [.. FileIndex.Kinds.Keys]);
    static readonly ToolParam WhatParam = new("what", "\"folder\" if the user said folder, \"file\" if they said file; leave it out otherwise", Choices: ["file", "folder"]);
    static readonly ToolParam InParam = new("in", "Optional folder it's in, e.g. \"downloads\" or a full path");

    static readonly string Home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);

    // ------------------------------------------------------------------ finding the item

    /// <summary>"~\Downloads\a.pdf" (how Bolt shows paths) → a full path.</summary>
    static string Expand(string p) => p.StartsWith("~\\") || p.StartsWith("~/") ? Path.Combine(Home, p[2..]) : p;

    /// <summary>A known folder ("downloads"), a full path, or a folder found by name → its path and a short label.</summary>
    static async Task<(string Path, string Label)?> FindFolder(string spoken)
    {
        spoken = Expand(spoken.Trim());
        if (spoken.Length == 0) return null;
        // "copy X into it": a pronoun isn't a folder name (the AI must pass the name or path)
        if (Regex.IsMatch(spoken, @"^(it|that|this|there|here|them|that folder|this folder|the folder|the new folder)$", RegexOptions.IgnoreCase)) return null;
        if (KnownFolders.Find(spoken) is { } k)
            return !k.Target.StartsWith("shell:") && Directory.Exists(k.Target) ? (k.Target, k.Label) : null;
        if (Path.IsPathRooted(spoken)) return Directory.Exists(spoken) ? (spoken.TrimEnd('\\'), Path.GetFileName(spoken.TrimEnd('\\'))) : null;
        string name = Regex.Replace(spoken, @"\s+(folder|directory)$", "", RegexOptions.IgnoreCase).Trim();
        // a folder just made ("make a folder called hard test box … and copy X into it") isn't in Windows Search yet:
        // look for that exact name in the usual places first (the index sent the copy to a folder called "edited", 2026-12-09)
        foreach (var root in new[] { Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), Environment.GetFolderPath(Environment.SpecialFolder.Desktop),
                                     KnownFolders.Downloads, Environment.GetFolderPath(Environment.SpecialFolder.MyPictures),
                                     Environment.GetFolderPath(Environment.SpecialFolder.MyMusic), Environment.GetFolderPath(Environment.SpecialFolder.MyVideos), Home })
        {
            if (root.Length == 0) continue;
            string d = Path.Combine(root, name);
            if (Directory.Exists(d)) return (d, Path.GetFileName(d));
        }
        var hits = Plausible(await FileIndex.SearchAsync(name, folders: true, top: 10), name);
        if (hits.Count == 0 || (hits.Count > 1 && hits[0].Score <= hits[1].Score)) return null;
        return (hits[0].Path, hits[0].Name);
    }

    /// <summary>
    /// Index results that really are what was said: every spoken word is in the name, and the item isn't inside a
    /// program's own files (hidden ".folders", node_modules, Python packages). "Rename the windows folder" found a folder
    /// called "window" deep inside another project's hidden .agents folder and renamed it (2026-12-09).
    /// </summary>
    static readonly List<string> Touched = [];

    /// <summary>What Bolt itself just made, renamed or moved. Windows Search needs a while to notice, so "rename A to B and then move it"
    /// didn't find B (2026-12-23).</summary>
    static void Touch(string path)
    {
        lock (Touched) { Touched.Remove(path); Touched.Insert(0, path); if (Touched.Count > 20) Touched.RemoveAt(20); }
    }

    /// <summary>The newest of those with exactly this name (with or without its extension).</summary>
    static FileHit? JustTouched(string words, string what, string kind, string? under)
    {
        if (kind.Length > 0) return null;
        lock (Touched)
            foreach (var t in Touched)
            {
                bool folder = Directory.Exists(t);
                if (!folder && !File.Exists(t) || what == "folder" && !folder || what == "file" && folder) continue;
                if (under is not null && !t.StartsWith(under.TrimEnd('\\') + "\\", StringComparison.OrdinalIgnoreCase)) continue;
                string n = Path.GetFileName(t);
                if (n.Equals(words, StringComparison.OrdinalIgnoreCase) || !folder && Path.GetFileNameWithoutExtension(n).Equals(words, StringComparison.OrdinalIgnoreCase))
                    return new FileHit(t, n, DateTime.Now, folder);
            }
        return null;
    }

    static List<FileHit> Plausible(List<FileHit> hits, string spoken)
    {
        var words = Regex.Matches(spoken.ToLowerInvariant(), @"[\p{L}\p{N}]+").Select(m => m.Value)
            .Where(w => !Generic.Contains(w)).ToList();
        return hits.Where(h =>
        {
            if (Internal(h.Path) is not null) return false;
            string n = h.Name.ToLowerInvariant();
            // "notes" also finds "note.txt"; the words that only say what kind of file it is don't have to be in the name.
            // Short words must start a word of the name: "it" isn't "edited" (a copy "into it" went to "edited", 2026-12-09)
            var tokens = Regex.Matches(n, @"[\p{L}\p{N}]+").Select(m => m.Value).ToList();
            return words.All(w => w.Length <= 3 ? tokens.Any(t => t.StartsWith(w))
                : n.Contains(w) || (w.EndsWith('s') && n.Contains(w[..^1])));
        }).ToList();
    }

    static readonly HashSet<string> Generic =
    [
        "the", "my", "a", "an", "file", "folder", "called", "named", "sheet", "spreadsheet", "document", "doc", "docs", "pdf",
        "photo", "picture", "pic", "image", "video", "song", "presentation", "slides", "text", "word", "excel",
    ];

    static readonly HashSet<string> InternalDirs = new(StringComparer.OrdinalIgnoreCase)
        { "node_modules", "site-packages", "dist-packages", "venv", "__pycache__", "bower_components" };

    /// <summary>Why a path is part of a program's own files (null if it's an ordinary file of the user's).</summary>
    static string? Internal(string path) =>
        path.Split('\\', StringSplitOptions.RemoveEmptyEntries).Skip(1)
            .Any(seg => (seg.StartsWith('.') && seg.Length > 1 && !seg.Contains(' ')) || InternalDirs.Contains(seg))
            ? "That's inside a program's own files" : null;

    /// <summary>
    /// The one file or folder a call means. Problem (nothing changed) if none, several equally good, or "everything".
    /// </summary>
    static async Task<(FileHit? Hit, ToolResult? Problem)> Resolve(ToolCall c, ToolContext ctx)
    {
        string words = Expand(c.Arg("name").Trim().Trim('"', '“', '”')), kind = c.Arg("kind"), what = c.Arg("what");
        if (Regex.IsMatch(words, @"^(all|everything|every thing|\*.*)$|\b(everything|all (my |the |of )?(files|folders|of them|stuff))\b|[*?]", RegexOptions.IgnoreCase))
            return (null, ToolResult.Fail("One at a time", "Bolt changes one file or folder at a time — say which one"));
        if (Regex.IsMatch(words, @"^(the |my )?(windows|win dows|system ?32|program ?files( \(?x86\)?)?|program ?data|app ?data|users|boot)( folder| directory)?$", RegexOptions.IgnoreCase))
            return (null, ToolResult.Fail("I won't touch that", "Bolt doesn't change Windows, program or app files"));
        if (Path.IsPathRooted(words))
        {
            if (File.Exists(words)) return (new FileHit(words, Path.GetFileName(words), File.GetLastWriteTime(words), false), null);
            if (Directory.Exists(words)) return (new FileHit(words.TrimEnd('\\'), Path.GetFileName(words.TrimEnd('\\')), Directory.GetLastWriteTime(words), true), null);
            return (null, ToolResult.Fail("That isn't there", FileTools.Shorten(words)));
        }
        string? under = null;
        if (c.Arg("in").Length > 0)
        {
            if (await FindFolder(c.Arg("in")) is not { } f) return (null, ToolResult.Fail($"I can't find the {c.Arg("in")} folder", ""));
            under = f.Path;
        }
        if (JustTouched(words, what, kind, under) is { } just) return (just, null);
        ctx.Progress($"Looking for {words}…");
        var hits = what == "folder" ? [] : await FileIndex.SearchAsync(words, kind.Length > 0 ? kind : null, top: 10, under: under);
        if (hits.Count == 0 && what != "file" && kind.Length == 0) hits = await FileIndex.SearchAsync(words, folders: true, top: 5, under: under);
        hits = hits.Where(h => File.Exists(h.Path) || Directory.Exists(h.Path)).ToList();   // the index can lag behind a change
        hits = Plausible(hits, words);
        // the AI had to guess "file" or "folder" and guessed wrong ("rename tough mango to tough guava", 2026-12-23)
        if (hits.Count == 0 && what.Length > 0 && kind.Length == 0)
            hits = Plausible((await FileIndex.SearchAsync(words, folders: what == "file", top: 5, under: under))
                .Where(h => File.Exists(h.Path) || Directory.Exists(h.Path)).ToList(), words);
        if (hits.Count == 0) return (null, ToolResult.Fail($"Nothing called “{words}”", "Not found in your folders (Windows Search)"));
        if (hits.Count > 1 && hits[0].Score <= hits[1].Score)
        {
            var same = hits.Where(h => h.Score == hits[0].Score).ToList();
            string list = string.Join("; ", same.Take(3).Select(h => FileTools.Shorten(h.Path)));
            return (null, ToolResult.Fail($"Found {FileTools.Count(same.Count)} called “{words}” — which one?", list));
        }
        return (hits[0], null);
    }

    static bool Inside(string path, string dir) =>
        dir.Length > 0 && (path.Equals(dir.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase)
                           || path.StartsWith(dir.TrimEnd('\\') + "\\", StringComparison.OrdinalIgnoreCase));

    static readonly string[] SystemDirs =
    [
        Environment.GetFolderPath(Environment.SpecialFolder.Windows), Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
        Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86), Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),
        Path.Combine(Home, "AppData"),
    ];

    /// <summary>The folders people keep things in: changing what's inside is fine, changing the folder itself is not.</summary>
    static string[] MainFolders() =>
    [
        Home, KnownFolders.Downloads, Environment.GetFolderPath(Environment.SpecialFolder.Desktop),
        Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), Environment.GetFolderPath(Environment.SpecialFolder.MyPictures),
        Environment.GetFolderPath(Environment.SpecialFolder.MyMusic), Environment.GetFolderPath(Environment.SpecialFolder.MyVideos),
        Path.Combine(Home, "OneDrive"),
    ];

    /// <summary>Why Bolt won't change this item (null if it may).</summary>
    static string? Forbidden(string path)
    {
        string full = Path.GetFullPath(path).TrimEnd('\\');
        if (string.Equals(Path.GetPathRoot(full)?.TrimEnd('\\'), full, StringComparison.OrdinalIgnoreCase)) return "That's a whole drive";
        if (SystemDirs.Any(d => Inside(full, d))) return "Bolt doesn't change Windows, program or app files";
        if (Internal(full) is { } inside) return inside;
        if (MainFolders().Any(d => full.Equals(d.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase))) return "That's one of your main folders";
        try { if (File.GetAttributes(full).HasFlag(FileAttributes.System)) return "It's a system file"; } catch { }
        return null;
    }

    /// <summary>Why Bolt won't put things in this folder (null if it may).</summary>
    static string? ForbiddenTarget(string dir) =>
        SystemDirs.Any(d => Inside(Path.GetFullPath(dir).TrimEnd('\\'), d)) ? "Bolt doesn't put files in Windows, program or app folders" : null;

    static string Folder(string path) => Path.GetFileName(Path.GetDirectoryName(path)?.TrimEnd('\\') ?? "") is { Length: > 0 } f ? f : Path.GetDirectoryName(path) ?? "";

    static bool Exists(string p) => File.Exists(p) || Directory.Exists(p);

    static bool SameDrive(string a, string b) => string.Equals(Path.GetPathRoot(a), Path.GetPathRoot(b), StringComparison.OrdinalIgnoreCase);

    /// <summary>Moves a file or folder, also across drives (Windows' own copy, with its progress window when slow).</summary>
    static async Task<bool> MovePath(string from, string to)
    {
        if (SameDrive(from, to))
        {
            if (Directory.Exists(from)) Directory.Move(from, to); else File.Move(from, to);
            Touch(to);
            return Exists(to);
        }
        await Task.Run(() => Shell.Op(Shell.FO_MOVE, from, to, Shell.FOF_NOCONFIRMMKDIR | Shell.FOF_NOERRORUI));
        return Exists(to) && !Exists(from);
    }

    /// <summary>Sends a path to the Recycle Bin; never deletes permanently without Windows warning first.</summary>
    static Task<int> RecyclePath(string path) => Task.Run(() => Shell.Op(Shell.FO_DELETE, path, null,
        Shell.FOF_ALLOWUNDO | Shell.FOF_NOCONFIRMATION | Shell.FOF_SILENT | Shell.FOF_NOERRORUI | Shell.FOF_WANTNUKEWARNING));

    static readonly char[] Bad = Path.GetInvalidFileNameChars();

    /// <summary>A spoken name made safe for a file name ("" if it can't be).</summary>
    static string CleanName(string s)
    {
        s = Regex.Replace(s.Trim().Trim('"', '“', '”', '\''), @"\s+", " ").TrimEnd('.', ' ');
        return s.Length == 0 || s.IndexOfAny(Bad) >= 0 || s is "." or ".." ? "" : s;
    }

    // ------------------------------------------------------------------ tools

    sealed class RenameItem : ITool
    {
        public string Name => "rename_item";
        public string Description => "Rename one file or folder. A file keeps its extension unless a new one is given. \"undo_last\" changes it back.";
        public IReadOnlyList<ToolParam> Params => [ItemParam, new("to", "The new name", Required: true), KindParam, WhatParam, InParam];
        public Risk RiskOf(ToolCall c) => Risk.Change;

        public async Task<ToolResult> RunAsync(ToolCall c, ToolContext ctx)
        {
            var (hit, problem) = await Resolve(c, ctx);
            if (hit is null) return problem!;
            if (Forbidden(hit.Path) is { } why) return ToolResult.Fail($"I won't rename {hit.Name}", why);
            string name = CleanName(c.Arg("to"));
            if (name.Length == 0) return ToolResult.Fail("That name won't work", "File names can't have \\ / : * ? \" < > |");
            if (!hit.IsFolder && Path.GetExtension(name).Length == 0) name += Path.GetExtension(hit.Path);
            string to = Path.Combine(Path.GetDirectoryName(hit.Path)!, name);
            if (to.Equals(hit.Path, StringComparison.Ordinal)) return ToolResult.Fail($"It's already called {name}");
            if (Exists(to) && !to.Equals(hit.Path, StringComparison.OrdinalIgnoreCase))
                return ToolResult.Fail($"There's already a {name} there", FileTools.Shorten(Path.GetDirectoryName(to)!));
            await MovePath(hit.Path, to);
            if (!Exists(to)) return ToolResult.Fail($"{hit.Name} wasn't renamed", "Is it open in an app?");
            string old = hit.Name, from = hit.Path;
            UndoStack.Push($"rename {name} back to {old}", async () =>
                Exists(from) && !from.Equals(to, StringComparison.OrdinalIgnoreCase) ? ToolResult.Fail($"There's already a {old} there")
                : await MovePath(to, from) ? new(true, $"Renamed it back to {old}") : ToolResult.Fail($"Couldn't rename {name} back"));
            return new(true, $"Renamed it to {name}", $"Was {old} · say “undo” to change it back");
        }
    }

    sealed class MoveItem(bool copy) : ITool
    {
        public string Name => copy ? "copy_item" : "move_item";
        public string Description => copy
            ? "Copy one file or folder into another folder (Downloads, Documents, Desktop, a folder by name, or a full path). \"undo_last\" removes the copy."
            : "Move one file or folder into another folder (Downloads, Documents, Desktop, a folder by name, or a full path). \"undo_last\" moves it back.";
        public IReadOnlyList<ToolParam> Params => [ItemParam, new("to", "The folder to put it in", Required: true), KindParam, WhatParam, InParam];
        public Risk RiskOf(ToolCall c) => Risk.Change;

        public async Task<ToolResult> RunAsync(ToolCall c, ToolContext ctx)
        {
            var (hit, problem) = await Resolve(c, ctx);
            if (hit is null) return problem!;
            if (!copy && Forbidden(hit.Path) is { } why) return ToolResult.Fail($"I won't move {hit.Name}", why);
            if (await FindFolder(c.Arg("to")) is not { } dest) return ToolResult.Fail($"I can't find the {c.Arg("to")} folder", "Say Downloads, Documents, Desktop, or the folder's name");
            if (ForbiddenTarget(dest.Path) is { } no) return ToolResult.Fail($"I won't put it in {dest.Label}", no);
            string to = Path.Combine(dest.Path, hit.Name);
            if (string.Equals(Path.GetDirectoryName(hit.Path), dest.Path.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase))
                return ToolResult.Fail($"{hit.Name} is already in {dest.Label}");
            if (hit.IsFolder && Inside(dest.Path, hit.Path)) return ToolResult.Fail($"A folder can't go inside itself");
            if (Exists(to)) return ToolResult.Fail($"{dest.Label} already has a {hit.Name}", "Nothing was changed");
            ctx.Progress($"{(copy ? "Copying" : "Moving")} {hit.Name}…");
            string from = hit.Path, name = hit.Name;
            if (copy)
            {
                int rc = await Task.Run(() => Shell.Op(Shell.FO_COPY, from, dest.Path, Shell.FOF_NOCONFIRMMKDIR | Shell.FOF_NOERRORUI));
                if (!Exists(to)) return ToolResult.Fail($"{name} wasn't copied", rc == Shell.Aborted ? "The copy was stopped" : $"Windows said no (code {rc})");
                UndoStack.Push($"remove the copy of {name} from {dest.Label}", async () =>
                    await RecyclePath(to) == 0 && !Exists(to) ? new(true, $"Removed the copy of {name}", "It's in the Recycle Bin") : ToolResult.Fail("Couldn't remove the copy"));
                return new(true, $"Copied {name} to {dest.Label}", "Say “undo” to remove the copy");
            }
            if (!await MovePath(from, to)) return ToolResult.Fail($"{name} wasn't moved", "Is it open in an app?");
            UndoStack.Push($"move {name} back to {Folder(from)}", async () =>
                Exists(from) ? ToolResult.Fail($"There's already a {name} in {Folder(from)}")
                : await MovePath(to, from) ? new(true, $"Moved {name} back to {Folder(from)}") : ToolResult.Fail($"Couldn't move {name} back"));
            return new(true, $"Moved {name} to {dest.Label}", "Say “undo” to move it back");
        }
    }

    sealed class CreateFolder : ITool
    {
        public string Name => "create_folder";
        public string Description => "Make a new empty folder, on the Desktop unless the user says where (Downloads, Documents, a folder by name or path).";
        public IReadOnlyList<ToolParam> Params => [new("name", "The new folder's name", Required: true), new("in", "Where to make it, e.g. \"documents\"; leave it out for the Desktop")];
        public Risk RiskOf(ToolCall c) => Risk.Change;

        public async Task<ToolResult> RunAsync(ToolCall c, ToolContext ctx)
        {
            string name = CleanName(c.Arg("name"));
            if (name.Length == 0) return ToolResult.Fail("That name won't work", "Folder names can't have \\ / : * ? \" < > |");
            var parent = c.Arg("in").Length > 0 ? await FindFolder(c.Arg("in"))
                : (Environment.GetFolderPath(Environment.SpecialFolder.Desktop), "Desktop");
            if (parent is not { } p) return ToolResult.Fail($"I can't find the {c.Arg("in")} folder", "");
            if (ForbiddenTarget(p.Path) is { } no) return ToolResult.Fail($"I won't make a folder in {p.Label}", no);
            string dir = Path.Combine(p.Path, name);
            if (Exists(dir)) return ToolResult.Fail($"{p.Label} already has a {name}");
            Directory.CreateDirectory(dir);
            Touch(dir);
            UndoStack.Push($"remove the new folder {name}", async () =>
            {
                if (!Directory.Exists(dir)) return ToolResult.Fail($"{name} isn't there any more");
                if (!Directory.EnumerateFileSystemEntries(dir).Any()) { Directory.Delete(dir); return new(true, $"Removed the folder {name}"); }
                return await RecyclePath(dir) == 0 && !Exists(dir) ? new(true, $"Removed the folder {name}", "It had files, so it's in the Recycle Bin") : ToolResult.Fail($"Couldn't remove {name}");
            });
            return new(true, $"Made the folder {name}", $"In {p.Label} · {FileTools.Shorten(dir)}");   // the path, so the AI can put things in it
        }
    }

    sealed class RecycleItem : IRiskyTool
    {
        public string Name => "recycle_item";
        public string Description => "Delete one file or folder by moving it to the Recycle Bin, where it can be restored. Bolt asks the user first. Only one item per call; never everything in a folder.";
        public IReadOnlyList<ToolParam> Params => [ItemParam, KindParam, WhatParam, InParam];
        public Risk RiskOf(ToolCall c) => Risk.Risky;
        public Task<ToolResult> RunAsync(ToolCall c, ToolContext ctx) => Task.FromResult(ToolResult.Fail("That needs your OK"));

        public async Task<(ToolResult? Problem, Prepared? Plan)> PrepareAsync(ToolCall c, ToolContext ctx)
        {
            var (hit, problem) = await Resolve(c, ctx);
            if (hit is null) return (problem, null);
            if (Forbidden(hit.Path) is { } why) return (ToolResult.Fail($"I won't delete {hit.Name}", why), null);
            var drive = new DriveInfo(Path.GetPathRoot(hit.Path)!);
            if (drive.DriveType != DriveType.Fixed)   // USB sticks and network drives have no Recycle Bin: it would be gone for good
                return (ToolResult.Fail($"I won't delete {hit.Name}", "That drive has no Recycle Bin, and Bolt never deletes for good"), null);
            string path = hit.Path, name = hit.Name, from = Folder(path);
            return (null, new Prepared($"Delete {name}?", $"From {from} — it goes to the Recycle Bin", async () =>
            {
                int rc = await RecyclePath(path);
                if (Exists(path)) return ToolResult.Fail($"{name} wasn't deleted", rc == Shell.Aborted ? "It was stopped" : "Is it open in an app?");
                var bin = await Task.Run(() => RecycleBin.Find(path));
                if (bin is null)
                {
                    Log.Warning("Recycle: {Path} is gone but wasn't found in the Recycle Bin", path);
                    return new(true, $"Deleted {name}", "Windows didn't keep it in the Recycle Bin");
                }
                UndoStack.Push($"put {name} back in {from}", () => Task.Run(() => RecycleBin.Restore(bin.Value, path, name)));
                return new(true, $"Moved {name} to the Recycle Bin", "Say “undo” to put it back");
            }));
        }
    }

    sealed class CloseApp : IRiskyTool
    {
        public string Name => "close_app";
        public string Description => "Close an app's windows, like clicking its X (it may ask to save). Bolt asks the user first.";
        public IReadOnlyList<ToolParam> Params => [new("app", "App name, e.g. \"Chrome\", \"Word\"", Required: true)];
        public Risk RiskOf(ToolCall c) => Risk.Risky;
        public Task<ToolResult> RunAsync(ToolCall c, ToolContext ctx) => Task.FromResult(ToolResult.Fail("That needs your OK"));

        public async Task<(ToolResult? Problem, Prepared? Plan)> PrepareAsync(ToolCall c, ToolContext ctx)
        {
            var wins = await ctx.Ui.InvokeAsync(() =>
            {
                var w = WindowTools.Find(c.Arg("app"));
                return w is null ? [] : WindowTools.Windows().Where(x => x.Exe.Equals(w.Exe, StringComparison.OrdinalIgnoreCase)).ToList();
            });
            if (wins.Count == 0 && Regex.IsMatch(c.Arg("app"), @"^(all|every)\b|\b(apps|windows|everything)$", RegexOptions.IgnoreCase))
                return (ToolResult.Fail("I close one app at a time", "Say its name, like “close Notepad”"), null);
            if (wins.Count == 0) return (ToolResult.Fail($"{Cap(c.Arg("app"))} isn't open", "No window with that name"), null);
            string app = wins[0].App;
            return (null, new Prepared($"Close {app}?", wins.Count == 1 ? "It may ask you to save first" : $"{wins.Count} windows — they may ask you to save first", async () =>
            {
                foreach (var w in wins) PostMessage(w.Hwnd, 0x0010 /* WM_CLOSE */, IntPtr.Zero, IntPtr.Zero);
                for (int k = 0; k < 12 && wins.Any(w => IsWindow(w.Hwnd) && IsWindowVisible(w.Hwnd)); k++) await Task.Delay(250);
                int left = wins.Count(w => IsWindow(w.Hwnd) && IsWindowVisible(w.Hwnd));
                Log.Information("Close {App}: {Closed} of {All} windows closed", app, wins.Count - left, wins.Count);
                return left == 0 ? new(true, $"Closed {app}")
                    : new(true, $"{app} is still open", left == wins.Count ? "It may be asking you to save — check its window" : $"{left} window(s) are still open — they may be asking to save");
            }));
        }
    }

    sealed class LockPc : ITool
    {
        public string Name => "lock_pc";
        public string Description => "Lock the PC (the sign-in screen). Nothing is closed.";
        public IReadOnlyList<ToolParam> Params => [];
        public Risk RiskOf(ToolCall c) => Risk.Change;

        public Task<ToolResult> RunAsync(ToolCall c, ToolContext ctx)
        {
            Later("lock", () => LockWorkStation());
            return Task.FromResult(DryRunPower ? Pretended("Locking the PC") : new ToolResult(true, "Locking the PC", ""));
        }
    }

    sealed class Power(string name, string description, string question, string detail, string doing) : IRiskyTool
    {
        public string Name => name;
        public string Description => description;
        public IReadOnlyList<ToolParam> Params => [];
        public Risk RiskOf(ToolCall c) => Risk.Risky;
        public Task<ToolResult> RunAsync(ToolCall c, ToolContext ctx) => Task.FromResult(ToolResult.Fail("That needs your OK"));

        public Task<(ToolResult? Problem, Prepared? Plan)> PrepareAsync(ToolCall c, ToolContext ctx) =>
            Task.FromResult<(ToolResult?, Prepared?)>((null, new Prepared(question, detail, () =>
            {
                Later(name, name switch
                {
                    "sleep_pc" => () => SetSuspendState(false, false, false),
                    "restart_pc" => () => Process.Start(new ProcessStartInfo("shutdown.exe", "/r /t 0") { CreateNoWindow = true, UseShellExecute = false }),
                    _ => () => Process.Start(new ProcessStartInfo("shutdown.exe", "/s /t 0") { CreateNoWindow = true, UseShellExecute = false }),
                });
                return Task.FromResult(DryRunPower ? Pretended(doing) : new ToolResult(true, doing, ""));
            })));
    }

    /// <summary>After 2.5 s, so Bolt's reply is shown and spoken first. Dev tests only log it.</summary>
    /// <summary>The phone's Lock button.</summary>
    internal static void LockSoon() => Later("lock", () => LockWorkStation());

    static void Later(string what, Action act) => Task.Delay(2500).ContinueWith(_ =>
    {
        if (DryRunPower) { Log.Warning("DEV dry run: {What} not done", what); return; }
        Log.Information("Power: {What}", what);
        try { act(); } catch (Exception ex) { Log.Warning(ex, "Power: {What} failed", what); }
    });

    sealed class UndoLast : ITool
    {
        public string Name => "undo_last";
        public string Description => "Undo Bolt's last change: a rename, move, copy, new folder, or a file sent to the Recycle Bin. Only when the user asks to undo or put something back.";
        public IReadOnlyList<ToolParam> Params => [];
        public Risk RiskOf(ToolCall c) => Risk.Change;

        public async Task<ToolResult> RunAsync(ToolCall c, ToolContext ctx)
        {
            if (UndoStack.Pop() is not { } last) return ToolResult.Fail("Nothing to undo", "Bolt undoes its own changes since it started");
            ctx.Progress($"Undo: {last.What}…");
            return await last.Undo();
        }
    }

    static string Cap(string s) => s.Length == 0 ? s : char.ToUpperInvariant(s[0]) + s[1..];

    [DllImport("user32.dll")] static extern bool PostMessage(IntPtr h, uint msg, IntPtr w, IntPtr l);
    [DllImport("user32.dll")] static extern bool IsWindow(IntPtr h);
    [DllImport("user32.dll")] static extern bool IsWindowVisible(IntPtr h);
    [DllImport("user32.dll")] static extern bool LockWorkStation();
    [DllImport("powrprof.dll")] static extern bool SetSuspendState(bool hibernate, bool force, bool wakeupEventsDisabled);
}

/// <summary>Bolt's own changes since it started, newest last (at most 10, in memory only), each with how to reverse it.</summary>
public static class UndoStack
{
    public sealed record Entry(string What, Func<Task<ToolResult>> Undo);
    static readonly List<Entry> Items = [];
    static readonly object Gate = new();

    public static void Push(string what, Func<Task<ToolResult>> undo)
    {
        lock (Gate) { Items.Add(new(what, undo)); if (Items.Count > 10) Items.RemoveAt(0); }
        Log.Information("Undo saved: {What}", what);
    }

    public static Entry? Pop()
    {
        lock (Gate)
        {
            if (Items.Count == 0) return null;
            var e = Items[^1];
            Items.RemoveAt(Items.Count - 1);
            return e;
        }
    }
}

/// <summary>
/// Finding a deleted item in the Recycle Bin so "undo" can put it back. Each drive's bin has, per user,
/// $I… (original path, size, time) and $R… (the item itself) with the same ending. Language-independent, no COM.
/// </summary>
public static class RecycleBin
{
    public static (string R, string I)? Find(string original)
    {
        string dir = Path.Combine(Path.GetPathRoot(original)!, "$Recycle.Bin", WindowsIdentity.GetCurrent().User!.Value);
        for (int attempt = 0; attempt < 6; attempt++)
        {
            try
            {
                foreach (var i in new DirectoryInfo(dir).EnumerateFiles("$I*").Where(f => f.LastWriteTimeUtc > DateTime.UtcNow.AddMinutes(-2))
                             .OrderByDescending(f => f.LastWriteTimeUtc))
                {
                    if (!string.Equals(OriginalPath(i.FullName), original.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase)) continue;
                    string r = Path.Combine(dir, "$R" + i.Name[2..]);
                    if (File.Exists(r) || Directory.Exists(r)) return (r, i.FullName);
                }
            }
            catch (Exception ex) { Log.Warning(ex, "Recycle Bin not readable"); return null; }
            Thread.Sleep(150);
        }
        return null;
    }

    /// <summary>The path an $I file says the item came from (Windows 10+ writes version 2; older, version 1).</summary>
    static string? OriginalPath(string iFile)
    {
        var b = File.ReadAllBytes(iFile);
        if (b.Length < 28) return null;
        long version = BitConverter.ToInt64(b, 0);
        if (version == 2)
        {
            int chars = BitConverter.ToInt32(b, 24);
            if (chars <= 0 || 28 + chars * 2 > b.Length) return null;
            return Encoding.Unicode.GetString(b, 28, chars * 2).TrimEnd('\0').TrimEnd('\\');
        }
        return version == 1 && b.Length >= 24 + 520 ? Encoding.Unicode.GetString(b, 24, 520).TrimEnd('\0').TrimEnd('\\') : null;
    }

    public static ToolResult Restore((string R, string I) bin, string original, string name)
    {
        if (File.Exists(original) || Directory.Exists(original)) return ToolResult.Fail($"There's already a {name} there");
        if (!File.Exists(bin.R) && !Directory.Exists(bin.R)) return ToolResult.Fail($"{name} isn't in the Recycle Bin any more");
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(original)!);
            if (Directory.Exists(bin.R)) Directory.Move(bin.R, original); else File.Move(bin.R, original);
            File.Delete(bin.I);
        }
        catch (Exception ex)
        {
            Log.Warning(ex, "Couldn't restore {Name}", name);
            return ToolResult.Fail($"Couldn't put {name} back", "Restore it from the Recycle Bin");
        }
        return new(true, $"Put {name} back", $"In {Path.GetFileName(Path.GetDirectoryName(original))}");
    }
}

/// <summary>Windows' own file operations (SHFileOperation): Recycle Bin, and copies or moves across drives.</summary>
static class Shell
{
    public const uint FO_MOVE = 1, FO_COPY = 2, FO_DELETE = 3;
    public const ushort FOF_SILENT = 0x4, FOF_NOCONFIRMATION = 0x10, FOF_ALLOWUNDO = 0x40, FOF_NOCONFIRMMKDIR = 0x200,
        FOF_NOERRORUI = 0x400, FOF_WANTNUKEWARNING = 0x4000;
    public const int Aborted = -2;

    /// <summary>Runs on its own STA thread (the shell wants one) and blocks until done; 0 = success.</summary>
    public static int Op(uint func, string from, string? to, ushort flags)
    {
        int rc = -1;
        var t = new Thread(() =>
        {
            var op = new SHFILEOPSTRUCT { wFunc = func, pFrom = from + "\0\0", pTo = to is null ? null : to + "\0\0", fFlags = flags };
            rc = SHFileOperation(ref op);
            if (rc == 0 && op.fAnyOperationsAborted) rc = Aborted;
        });
        t.SetApartmentState(ApartmentState.STA);
        t.Start();
        t.Join();
        Log.Information("Shell op {Func} {From} → {To}: {Rc}", func, from, to ?? "", rc);
        return rc;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    struct SHFILEOPSTRUCT
    {
        public IntPtr hwnd;
        public uint wFunc;
        public string pFrom;
        public string? pTo;
        public ushort fFlags;
        [MarshalAs(UnmanagedType.Bool)] public bool fAnyOperationsAborted;
        public IntPtr hNameMappings;
        public string? lpszProgressTitle;
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)] static extern int SHFileOperation(ref SHFILEOPSTRUCT op);
}
