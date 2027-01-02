using System.IO;
using System.IO.Enumeration;
using System.Data.OleDb;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using Serilog;

namespace Bolt.Shell.Tools;

/// <summary>A file or folder found on this PC.</summary>
public sealed record FileHit(string Path, string Name, DateTime Modified, bool IsFolder)
{
    public int Score { get; init; }
}

/// <summary>
/// File and folder search through the Windows Search index (the same one Explorer's search box uses): instant, on
/// this PC, nothing to install. The index also holds program and package folders (Python packages, AppData, build
/// output), so those are dropped and the user's own folders are ranked first. Where Windows Search is switched off (many do that on a slow
/// laptop), Bolt looks through the user's folders itself.
/// </summary>
public static class FileIndex
{
    /// <summary>Spoken file kinds → Windows Search conditions.</summary>
    public static readonly Dictionary<string, string> Kinds = new()
    {
        ["pdf"] = "System.FileExtension = '.pdf'",
        ["word"] = "(System.FileExtension = '.doc' OR System.FileExtension = '.docx')",
        ["excel"] = "(System.FileExtension = '.xls' OR System.FileExtension = '.xlsx' OR System.FileExtension = '.csv')",
        ["powerpoint"] = "(System.FileExtension = '.ppt' OR System.FileExtension = '.pptx')",
        ["text"] = "System.FileExtension = '.txt'",
        ["zip"] = "(System.FileExtension = '.zip' OR System.FileExtension = '.rar' OR System.FileExtension = '.7z')",
        ["picture"] = "System.Kind = 'picture'",
        ["video"] = "System.Kind = 'video'",
        ["music"] = "System.Kind = 'music'",
        ["document"] = "System.Kind = 'document'",
    };

    /// <summary>The same kinds by the end of the name, for when there is no index.</summary>
    static readonly Dictionary<string, string[]> Endings = new()
    {
        ["pdf"] = [".pdf"], ["word"] = [".doc", ".docx"], ["excel"] = [".xls", ".xlsx", ".csv"], ["powerpoint"] = [".ppt", ".pptx"], ["text"] = [".txt"], ["zip"] = [".zip", ".rar", ".7z"],
        ["picture"] = [".jpg", ".jpeg", ".png", ".gif", ".bmp", ".webp", ".heic", ".tif", ".tiff", ".svg", ".jfif", ".avif"],
        ["video"] = [".mp4", ".mkv", ".mov", ".avi", ".wmv", ".webm", ".m4v", ".3gp"], ["music"] = [".mp3", ".wav", ".m4a", ".flac", ".aac", ".ogg", ".opus", ".wma"],
        ["document"] = [".pdf", ".doc", ".docx", ".xls", ".xlsx", ".csv", ".ppt", ".pptx", ".txt", ".rtf", ".odt", ".md"],
    };

    /// <summary>Spoken words for each kind ("photo" → picture, "sheet" → excel).</summary>
    public static string? KindOf(string word) => word.ToLowerInvariant().TrimEnd('s') switch
    {
        "pdf" => "pdf",
        "word" or "doc" or "docx" or "word document" or "word file" => "word",
        "excel" or "sheet" or "spreadsheet" or "excel sheet" or "excel file" or "csv" => "excel",
        "powerpoint" or "ppt" or "presentation" or "slide" or "deck" => "powerpoint",
        "text file" or "txt" or "text" => "text",
        "zip" or "zip file" or "archive" or "rar" => "zip",
        "photo" or "picture" or "image" or "pic" or "screenshot" or "png" or "jpg" or "jpeg" => "picture",
        "video" or "movie" or "clip" or "mp4" => "video",
        "song" or "music" or "audio" or "mp3" => "music",
        "document" or "doc file" => "document",
        _ => null,
    };

    static readonly string Home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);

    /// <summary>Folders where people keep their own files; hits there rank first.</summary>
    static string[] Preferred() =>
    [
        KnownFolders.Downloads, Environment.GetFolderPath(Environment.SpecialFolder.Desktop),
        Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), Environment.GetFolderPath(Environment.SpecialFolder.MyPictures),
        Environment.GetFolderPath(Environment.SpecialFolder.MyVideos), Environment.GetFolderPath(Environment.SpecialFolder.MyMusic),
        System.IO.Path.Combine(Home, "OneDrive"),
    ];

    /// <summary>Path parts that mean "program or package files, not the user's".</summary>
    static readonly Regex Junk = new(
        @"\\(appdata|site-packages|dist-packages|node_modules|\.venv|venv|env|__pycache__|\.git|\.vs|\.idea|miniconda3|anaconda3|" +
        @"bin|obj|packages|\.nuget|\.cache|\.conda|\$recycle\.bin|program files|program files \(x86\)|programdata|windows|" +
        @"default|public|tmp|temp)\\", RegexOptions.IgnoreCase | RegexOptions.Compiled);

    static int _warmed;
    /// <summary>The first query after start takes ~2.4 s (measured 2026-12-08), later ones ~0.2 s: pay that once, in the background.</summary>
    public static void WarmUp()
    {
        if (Interlocked.Exchange(ref _warmed, 1) == 1) return;
        Task.Run(() =>
        {
            var clock = System.Diagnostics.Stopwatch.StartNew();
            try
            {
                using var c = new OleDbConnection("Provider=Search.CollatorDSO;Extended Properties='Application=Windows';");
                c.Open();
                using var cmd = new OleDbCommand("SELECT TOP 1 System.ItemPathDisplay FROM SystemIndex WHERE System.Search.Store = 'file'", c);
                using var r = cmd.ExecuteReader();
                r.Read();
                Log.Information("File search: warmed up in {Ms} ms", clock.ElapsedMilliseconds);
            }
            catch (Exception ex) { NoIndex(ex); }
        });
    }

    static DateTime _noIndexUntil;
    static void NoIndex(Exception ex)
    {
        _noIndexUntil = DateTime.UtcNow.AddMinutes(10);
        Log.Warning("File search: Windows Search isn't answering ({Err}), so Bolt looks itself for the next ten minutes", ex.Message.Trim());
    }

    /// <summary>Without the index: looks through the folders one after the other, for as long as <paramref name="limit"/>.</summary>
    public static List<FileHit> Walk(IEnumerable<string> roots, IReadOnlyList<string> terms, string? kind, bool folders, TimeSpan limit)
    {
        var clock = System.Diagnostics.Stopwatch.StartNew();
        var hits = new List<FileHit>();
        HashSet<string> done = new(StringComparer.OrdinalIgnoreCase), seen = new(StringComparer.OrdinalIgnoreCase);      // folders looked through, files found
        var ends = kind is null ? null : Endings.GetValueOrDefault(kind);
        bool Fits(ReadOnlySpan<char> name)
        {
            foreach (var t in terms) if (!name.Contains(t, StringComparison.OrdinalIgnoreCase)) return false;
            if (ends is null) return true;
            foreach (var x in ends) if (name.EndsWith(x, StringComparison.OrdinalIgnoreCase)) return true;
            return false;
        }
        bool Skip(ReadOnlySpan<char> folder) => folder[0] == '.' || Junk.IsMatch($"\\{folder}\\");
        // hidden and system folders are skipped: among them are Windows' old names ("My Music"), which lead back into the same folders
        var how = new EnumerationOptions { IgnoreInaccessible = true, RecurseSubdirectories = true, MaxRecursionDepth = 8, AttributesToSkip = FileAttributes.Hidden | FileAttributes.System };
        foreach (var root in roots.Select(r => r.TrimEnd('\\') is { Length: 2 } drive ? drive + "\\" : r.TrimEnd('\\')).Where(Directory.Exists))
        {
            if (!done.Add(root)) continue;
            if (clock.Elapsed > limit || hits.Count >= 400) break;
            var found = new FileSystemEnumerable<FileHit>(root, (ref FileSystemEntry e) => new FileHit(e.ToFullPath(), e.FileName.ToString(), e.LastWriteTimeUtc.LocalDateTime, e.IsDirectory), how)
            {
                ShouldIncludePredicate = (ref FileSystemEntry e) => e.IsDirectory == folders && Fits(e.FileName) && !(folders && Skip(e.FileName)),
                ShouldRecursePredicate = (ref FileSystemEntry e) => clock.Elapsed < limit && !Skip(e.FileName) && !done.Contains(e.ToFullPath()),
            };
            foreach (var h in found) { if (seen.Add(h.Path)) hits.Add(h); if (hits.Count >= 400 || clock.Elapsed > limit) break; }
        }
        return hits;
    }

    /// <summary>The user's own folders first, then the rest of their home folder, then other drives.</summary>
    static IEnumerable<string> Everywhere() => Preferred().Where(p => p.Length > 0).Append(Home)
        .Concat(DriveInfo.GetDrives().Where(d => d.DriveType == DriveType.Fixed && d.Name[0] > 'C' && d.IsReady).Select(d => d.Name));

    /// <summary>
    /// Files (or folders) whose name contains every word of <paramref name="words"/>, best first. Runs off the UI thread.
    /// </summary>
    public static Task<List<FileHit>> SearchAsync(string words, string? kind = null, bool folders = false, int top = 20, string? under = null) => Task.Run(() =>
    {
        var terms = Regex.Split(words.ToLowerInvariant(), @"[^\p{L}\p{N}]+").Where(w => w.Length > 0).Take(6)
            // speech to text adds or drops a plural ("edits" for the "edited" folder): match on the stem
            .Select(w => w.Length > 4 && w.EndsWith('s') && !w.EndsWith("ss") ? w[..^1] : w).ToList();
        if (terms.Count == 0 && kind is null) return new List<FileHit>();
        var where = new List<string> { "System.Search.Store = 'file'" };
        where.AddRange(terms.Select(t => $"System.ItemNameDisplay LIKE '%{t.Replace("'", "''")}%'"));
        where.Add(folders ? "System.ItemType = 'Directory'" : "System.ItemType <> 'Directory'");
        if (kind is not null && Kinds.TryGetValue(kind, out var k)) where.Add(k);
        if (under is not null) where.Add($"SCOPE = 'file:{under.Replace("'", "''")}'");   // "the edited folder in downloads"
        string sql = "SELECT TOP 400 System.ItemPathDisplay, System.ItemNameDisplay, System.DateModified FROM SystemIndex WHERE "
                     + string.Join(" AND ", where) + " ORDER BY System.DateModified DESC";
        var clock = System.Diagnostics.Stopwatch.StartNew();
        var hits = new List<FileHit>();
        bool index = DateTime.UtcNow >= _noIndexUntil;
        if (index) try
        {
            using var c = new OleDbConnection("Provider=Search.CollatorDSO;Extended Properties='Application=Windows';");
            c.Open();
            using var cmd = new OleDbCommand(sql, c);
            using var r = cmd.ExecuteReader();
            while (r.Read())
            {
                if (r[0] is not string path || Junk.IsMatch(path + "\\")) continue;
                if (!path.StartsWith(Home, StringComparison.OrdinalIgnoreCase) && !Regex.IsMatch(path, @"^[D-Z]:\\", RegexOptions.IgnoreCase)) continue;
                hits.Add(new FileHit(path, r[1] as string ?? System.IO.Path.GetFileName(path), r[2] is DateTime d ? d.ToLocalTime() : DateTime.MinValue, folders));
            }
        }
        catch (Exception ex) { NoIndex(ex); index = false; }
        if (!index) hits = Walk(under is null ? Everywhere() : [under], terms, kind, folders, TimeSpan.FromSeconds(3));
        var preferred = Preferred();
        string phrase = string.Join(" ", terms);
        var ranked = hits.Select(h =>
        {
            string stem = Regex.Replace(System.IO.Path.GetFileNameWithoutExtension(h.Name).ToLowerInvariant(), @"[^\p{L}\p{N}]+", " ").Trim();
            int s = stem == phrase ? 6 : stem.StartsWith(phrase) ? 3 : 0;
            if (preferred.Any(p => h.Path.StartsWith(p + "\\", StringComparison.OrdinalIgnoreCase))) s += 3;
            if (folders) s -= Math.Min(4, h.Path.Count(ch => ch == '\\') - Home.Count(ch => ch == '\\') - 1);   // shallow folders first
            if (DateTime.Now - h.Modified < TimeSpan.FromDays(30)) s += 1;
            return h with { Score = s };
        }).OrderByDescending(h => h.Score).ThenByDescending(h => h.Modified).Take(top).ToList();
        Log.Information("File search {Words} {Kind} {What}: {N} of {Raw} hits in {Ms} ms", words, kind ?? "", folders ? "folders" : "files",
            ranked.Count, hits.Count, clock.ElapsedMilliseconds);
        return ranked;
    });
}

/// <summary>Folders Windows knows by name. Downloads has no Environment.SpecialFolder, so it is asked from the shell.</summary>
public static class KnownFolders
{
    public static string Downloads
    {
        get
        {
            var id = new Guid("374DE290-123F-4565-9164-39C4925E467B");
            if (SHGetKnownFolderPath(ref id, 0, IntPtr.Zero, out var p) == 0)
            {
                try { return Marshal.PtrToStringUni(p)!; } finally { Marshal.FreeCoTaskMem(p); }
            }
            return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads");
        }
    }

    /// <summary>"downloads", "my documents", "c drive", "this pc" → a path or shell: location (null if not a known name).</summary>
    public static (string Target, string Label)? Find(string spoken)
    {
        string s = Regex.Replace(spoken.ToLowerInvariant(), @"^(my|the)\s+|\s+(folder|directory)$", "").Trim();
        // how speech to text has written "downloads" here: "downwards" (2026-12-08), "down loads"
        s = Regex.Replace(s, @"^down ?(load|ward|lord)s?$", "downloads");
        s = Regex.Replace(s, @"^(my|the)\s+", "");
        var drive = Regex.Match(s, @"^(local disk )?([a-z])( drive|:)?( drive)?$");
        if (drive.Success && (s.Contains("drive") || s.Contains(':') || s.StartsWith("local disk")))
        {
            string root = char.ToUpperInvariant(drive.Groups[2].Value[0]) + ":\\";
            return Directory.Exists(root) ? (root, $"{root[0]} drive") : null;
        }
        return s switch
        {
            "download" or "downloads" => (Downloads, "Downloads"),
            "document" or "documents" => (Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "Documents"),
            "desktop" => (Environment.GetFolderPath(Environment.SpecialFolder.Desktop), "Desktop"),
            "picture" or "pictures" or "photo" or "photos" or "images" => (Environment.GetFolderPath(Environment.SpecialFolder.MyPictures), "Pictures"),
            "screenshot" or "screenshots" => (Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyPictures), "Screenshots"), "Screenshots"),
            "music" or "songs" => (Environment.GetFolderPath(Environment.SpecialFolder.MyMusic), "Music"),
            "video" or "videos" => (Environment.GetFolderPath(Environment.SpecialFolder.MyVideos), "Videos"),
            "home" or "user" or "user folder" or "home folder" => (Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "your home folder"),
            "this pc" or "my computer" or "computer" or "this computer" or "drives" => ("shell:MyComputerFolder", "This PC"),
            "recycle bin" or "trash" or "bin" => ("shell:RecycleBinFolder", "Recycle Bin"),
            "recent" or "recent files" or "recents" or "recent items" => ("shell:recent", "Recent files"),
            "onedrive" or "one drive" => (Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "OneDrive"), "OneDrive"),
            _ => null,
        };
    }

    [DllImport("shell32")] static extern int SHGetKnownFolderPath(ref Guid id, uint flags, IntPtr token, out IntPtr path);
}
