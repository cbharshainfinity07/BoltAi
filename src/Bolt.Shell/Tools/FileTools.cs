using System.Diagnostics;
using System.IO;
using Bolt.Shell.Sense;
using Serilog;

namespace Bolt.Shell.Tools;

/// <summary>
/// M1 file and folder tools: open a folder, open / find / show a file, recent files, the newest download.
/// All only open or show things (Risk.Safe); changing files (rename, move, delete) is M3.
/// </summary>
public static class FileTools
{
    public static IEnumerable<ITool> All() =>
    [
        new OpenFolder(), new OpenFile(), new FindFiles(), new ShowInFolder(), new RecentFiles(), new OpenLatestDownload(),
    ];

    static readonly ToolParam NameParam = new("name", "Words from the file name, e.g. \"resume\" or \"tax 2026\"", Required: true);
    static readonly ToolParam InParam = new("in", "Optional folder to look inside, e.g. \"downloads\" or a full path");
    /// <summary>"downloads" or a full path → the folder to search under (null if none given or not found).</summary>
    static string? Under(ToolCall c) => c.Arg("in") is { Length: > 0 } i
        ? KnownFolders.Find(i) is { } k && Directory.Exists(k.Target) ? k.Target : Directory.Exists(i) ? i : null : null;
    static readonly ToolParam KindParam = new("kind", "Type of file, only if the user said one (\"pdf\", \"picture\"); leave it out otherwise", Choices: [.. FileIndex.Kinds.Keys]);

    static string KindWord(string kind) => kind switch
    {
        "word" => "Word file", "excel" => "spreadsheet", "powerpoint" => "presentation", "text" => "text file",
        "zip" => "zip file", "picture" => "picture", "video" => "video", "music" => "song", "pdf" => "PDF", "document" => "document",
        _ => "file",
    };

    /// <summary>Opens a file, folder, or shell: location with its normal app, bringing the new window to the front.</summary>
    internal static async Task<bool> Launch(string target, string label, ToolContext ctx, bool select = false)
    {
        var shown = ctx.Ui.Invoke(() => WindowFront.ExpectWindow(label, ctx.Ui));
        try
        {
            if (select) Process.Start("explorer.exe", $"/select,\"{target}\"");
            else if (Directory.Exists(target) || target.StartsWith("shell:") || target.StartsWith("search-ms:"))
                Process.Start("explorer.exe", target.StartsWith("search-ms:") ? target : $"\"{target}\"");
            else Process.Start(new ProcessStartInfo(target) { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            Log.Warning(ex, "Couldn't open {Target}", target);
            return false;
        }
        // slow apps (Acrobat ~5 s) still come to the front when their window shows; don't hold the reply for them
        await Task.WhenAny(shown, Task.Delay(1500));
        return true;
    }

    /// <summary>
    /// Opens a file with its usual app. With no usual app set, Windows shows "How do you want to open this file?"
    /// (OpenWith.exe) instead; say so rather than "Opened" (an .mp4 on this PC, 2026-12-08).
    /// </summary>
    static async Task<ToolResult> OpenDocument(string path, string name, string detail, ToolContext ctx)
    {
        var since = DateTime.Now.AddSeconds(-1);
        if (!await Launch(path, name, ctx)) return ToolResult.Fail($"{name} didn't open", "Windows couldn't start an app for it");
        bool asking = false;
        foreach (var p in Process.GetProcessesByName("OpenWith"))
        {
            try { asking |= p.StartTime >= since; } catch { } finally { p.Dispose(); }
        }
        return asking
            ? new(true, $"Windows is asking which app opens {name}", "Pick one in the box Windows opened")
            : new(true, $"Opened {name}", detail);
    }

    /// <summary>An Explorer window searching the user's folders, like typing in Explorer's search box.</summary>
    internal static string SearchUri(string words, string kind)
    {
        string filter = kind switch
        {
            "pdf" => " ext:.pdf", "word" => " (ext:.doc OR ext:.docx)", "excel" => " (ext:.xls OR ext:.xlsx OR ext:.csv)",
            "powerpoint" => " (ext:.ppt OR ext:.pptx)", "text" => " ext:.txt", "zip" => " (ext:.zip OR ext:.rar OR ext:.7z)",
            "picture" => " kind:=picture", "video" => " kind:=video", "music" => " kind:=music", "document" => " kind:=document",
            _ => "",
        };
        string home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        return "search-ms:displayname=" + Uri.EscapeDataString($"Bolt · {words}".Trim())
               + "&crumb=location:" + Uri.EscapeDataString(home)
               + "&query=" + Uri.EscapeDataString((words + filter).Trim());
    }

    sealed class OpenFolder : ITool
    {
        public string Name => "open_folder";
        public string Description => "Open a folder in File Explorer: Downloads, Documents, Desktop, Pictures, Music, Videos, a drive (\"C drive\"), This PC, Recycle Bin, Recent files, or any folder by name or full path.";
        public IReadOnlyList<ToolParam> Params => [new("folder", "Folder name, known folder or full path", Required: true), InParam];
        public Risk RiskOf(ToolCall c) => Risk.Safe;

        public async Task<ToolResult> RunAsync(ToolCall c, ToolContext ctx)
        {
            string spoken = c.Arg("folder");
            if (KnownFolders.Find(spoken) is { } known)
            {
                if (!known.Target.StartsWith("shell:") && !Directory.Exists(known.Target))
                    return ToolResult.Fail($"There's no {known.Label} folder", known.Target);
                return await Launch(known.Target, known.Label, ctx) ? new(true, $"Opened {known.Label}") : ToolResult.Fail($"{known.Label} didn't open");
            }
            if (Path.IsPathRooted(spoken) && Directory.Exists(spoken))
                return await Launch(spoken, Path.GetFileName(spoken.TrimEnd('\\')), ctx) ? new(true, $"Opened {Path.GetFileName(spoken.TrimEnd('\\'))}") : ToolResult.Fail("It didn't open");
            ctx.Progress($"Looking for the {spoken} folder…");
            var hits = await FileIndex.SearchAsync(spoken, folders: true, top: 5, under: Under(c));
            if (hits.Count == 0) return ToolResult.Fail($"No folder called “{spoken}”", "Not found in your folders (Windows Search)");
            var best = hits[0];
            bool clear = hits.Count == 1 || best.Score > hits[1].Score;
            if (!clear)
            {
                await Launch(SearchUri(spoken, ""), "Search", ctx);
                return new(true, $"Found {hits.Count} folders called {spoken}", "Showing them in Explorer");
            }
            return await Launch(best.Path, best.Name, ctx) ? new(true, $"Opened {best.Name}", Shorten(best.Path)) : ToolResult.Fail($"{best.Name} didn't open");
        }
    }

    sealed class OpenFile : ITool
    {
        public string Name => "open_file";
        public string Description => "Find a file on this PC by words from its name (and optional type) and open it with its usual app. If several match equally, shows them in Explorer instead and opens nothing, unless newest is \"yes\".";
        public IReadOnlyList<ToolParam> Params => [NameParam, KindParam, InParam,
            new("newest", "\"yes\" to open the most recent of several matches (\"open the newest watch picture\")", Choices: ["yes", "no"])];
        public Risk RiskOf(ToolCall c) => Risk.Safe;

        public async Task<ToolResult> RunAsync(ToolCall c, ToolContext ctx)
        {
            string words = c.Arg("name"), kind = c.Arg("kind");
            // a full path (Bolt Watch opening a file that just arrived; Windows Search hasn't indexed it yet)
            if (Path.IsPathRooted(words) && File.Exists(words))
            {
                await Launch(words, Path.GetFileName(words), ctx);
                return new(true, $"Opened {Path.GetFileName(words)}");
            }
            ctx.Progress($"Looking for {words}…");
            var hits = await FileIndex.SearchAsync(words, kind.Length > 0 ? kind : null, top: 10, under: Under(c));
            string what = kind.Length > 0 ? KindWord(kind) : "file";
            if (hits.Count == 0) return ToolResult.Fail($"No {what} called “{words}”", "Not found in your folders (Windows Search)");
            var best = c.Arg("newest") == "yes" ? hits.MaxBy(h => h.Modified)! : hits[0];
            if (c.Arg("newest") != "yes" && hits.Count > 1 && best.Score <= hits[1].Score)
            {
                await Launch(SearchUri(words, kind), "Search", ctx);
                return new(true, $"Found {Count(hits.Count)} {what}s called {words}", "Showing them in Explorer — pick one (nothing opened)");
            }
            return await OpenDocument(best.Path, best.Name, Shorten(Path.GetDirectoryName(best.Path)!), ctx);
        }
    }

    sealed class FindFiles : ITool
    {
        public string Name => "find_files";
        public string Description => "Show the user a list of matching files in an Explorer search window; opens nothing. Only when they want to see or browse the matches, not before opening a file (use open_file for that).";
        public IReadOnlyList<ToolParam> Params => [NameParam with { Required = false }, KindParam];
        public Risk RiskOf(ToolCall c) => Risk.Safe;

        public async Task<ToolResult> RunAsync(ToolCall c, ToolContext ctx)
        {
            string words = c.Arg("name"), kind = c.Arg("kind");
            if (words.Length == 0 && kind.Length == 0) return ToolResult.Fail("What should I look for?", "Say a file name or a type");
            ctx.Progress($"Searching for {words} {(kind.Length > 0 ? KindWord(kind) + "s" : "")}…".Replace("  ", " "));
            var hits = await FileIndex.SearchAsync(words, kind.Length > 0 ? kind : null, top: 50);
            string what = kind.Length > 0 ? KindWord(kind) : "file";
            string label = words.Length > 0 ? $"{what}s called {words}" : $"{what}s";
            if (hits.Count == 0) return ToolResult.Fail($"No {label}", "Not found in your folders (Windows Search)");
            await Launch(SearchUri(words, kind), "Search", ctx);
            // "showing", not "opened": the AI read "Found 2 pictures, newest: X" as X being open (2026-12-08)
            return new(true, hits.Count == 1 ? $"Found 1 {what}: {hits[0].Name}" : $"Found {Count(hits.Count)} {label}",
                       $"Showing them in Explorer, nothing opened. Newest: {hits.MaxBy(h => h.Modified)!.Name}");
        }
    }

    sealed class ShowInFolder : ITool
    {
        public string Name => "show_in_folder";
        public string Description => "Find a file by name and open its folder in Explorer with the file selected (\"where is my resume\").";
        public IReadOnlyList<ToolParam> Params => [NameParam, KindParam];
        public Risk RiskOf(ToolCall c) => Risk.Safe;

        public async Task<ToolResult> RunAsync(ToolCall c, ToolContext ctx)
        {
            string words = c.Arg("name"), kind = c.Arg("kind");
            ctx.Progress($"Looking for {words}…");
            var hits = await FileIndex.SearchAsync(words, kind.Length > 0 ? kind : null, top: 10);
            if (hits.Count == 0)
            {
                hits = await FileIndex.SearchAsync(words, folders: true, top: 5);   // "where is my project folder"
                if (hits.Count == 0) return ToolResult.Fail($"I can't find “{words}”", "Not found in your folders (Windows Search)");
            }
            var best = hits[0];
            string folder = Path.GetFileName(Path.GetDirectoryName(best.Path)!) ?? "";
            return await Launch(best.Path, folder, ctx, select: true)
                ? new(true, $"{best.Name} is in {folder}", Shorten(Path.GetDirectoryName(best.Path)!))
                : ToolResult.Fail("Explorer didn't open");
        }
    }

    sealed class RecentFiles : ITool
    {
        public string Name => "recent_files";
        public string Description => "Show the files used most recently on this PC (Explorer's Recent items).";
        public IReadOnlyList<ToolParam> Params => [];
        public Risk RiskOf(ToolCall c) => Risk.Safe;

        public async Task<ToolResult> RunAsync(ToolCall c, ToolContext ctx)
        {
            var last = Recent.Items().FirstOrDefault();
            if (!await Launch("shell:recent", "Recent Items", ctx)) return ToolResult.Fail("Recent files didn't open");
            return new(true, "Your recent files", last is null ? "" : $"Last: {Path.GetFileName(last)}");
        }
    }

    sealed class OpenLatestDownload : ITool
    {
        public string Name => "open_latest_download";
        public string Description => "Open the single newest file in Downloads, whatever it is. Only when the user asks for their latest or last download.";
        public IReadOnlyList<ToolParam> Params => [];
        public Risk RiskOf(ToolCall c) => Risk.Safe;

        public async Task<ToolResult> RunAsync(ToolCall c, ToolContext ctx)
        {
            var dir = new DirectoryInfo(KnownFolders.Downloads);
            var newest = dir.Exists
                ? dir.EnumerateFiles().Where(f => !f.Attributes.HasFlag(FileAttributes.Hidden) &&
                    f.Extension.ToLowerInvariant() is not (".crdownload" or ".part" or ".tmp" or ".partial" or ".ini"))
                    .MaxBy(f => f.LastWriteTimeUtc)
                : null;
            if (newest is null) return ToolResult.Fail("Downloads is empty", KnownFolders.Downloads);
            return await OpenDocument(newest.FullName, newest.Name, $"Downloaded {When(newest.LastWriteTime)}", ctx);
        }
    }

    internal static string Count(int n) => n >= 50 ? "50+" : n.ToString();

    internal static string Shorten(string path)
    {
        string home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        return path.StartsWith(home, StringComparison.OrdinalIgnoreCase) ? "~" + path[home.Length..] : path;
    }

    static string When(DateTime t)
    {
        var ago = DateTime.Now - t;
        return ago.TotalMinutes < 2 ? "just now" : ago.TotalHours < 1 ? $"{(int)ago.TotalMinutes} min ago"
             : t.Date == DateTime.Today ? $"today {t:t}" : t.Date == DateTime.Today.AddDays(-1) ? $"yesterday {t:t}" : t.ToString("d MMM");
    }
}

/// <summary>Windows' Recent Items: shortcuts in %APPDATA%\Microsoft\Windows\Recent, newest first, resolved to existing files.</summary>
public static class Recent
{
    public static IEnumerable<string> Items()
    {
        var dir = new DirectoryInfo(Environment.GetFolderPath(Environment.SpecialFolder.Recent));
        if (!dir.Exists) yield break;
        var shell = Type.GetTypeFromProgID("WScript.Shell") is { } t ? Activator.CreateInstance(t) : null;
        if (shell is null) yield break;
        foreach (var lnk in dir.EnumerateFiles("*.lnk").OrderByDescending(f => f.LastWriteTimeUtc).Take(40))
        {
            string target = "";
            try { target = ((dynamic)shell).CreateShortcut(lnk.FullName).TargetPath as string ?? ""; } catch { }
            if (target.Length > 0 && File.Exists(target)) yield return target;
        }
    }
}
