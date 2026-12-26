using System.Text.RegularExpressions;
using Bolt.Shell.Tools;

namespace Bolt.Shell.Core;

/// <summary>
/// M1: files, folders and windows by voice, without AI. Each phrase becomes a tool call (Tools/ToolRegistry), the
/// same calls the AI planner will make in M2. Runs after YouTube / Spotify / known sites and before "search X"
/// (Google), so "search invoice pdf" finds files but "search rock and roll" still searches the web.
/// </summary>
public static partial class VoiceCommands
{
    static VoiceIntent Call(string tool, params (string, string)[] args) => new(VoiceIntentKind.Tool, Call: new ToolCall(tool, args));

    /// <summary>Folder words that are also app names ("open photos" is the Photos app): only a folder with "my" or "folder".</summary>
    static readonly Regex AmbiguousFolder = new(@"^(music|songs|videos?|photos?|pictures?|images|recent|onedrive|one drive)$");

    static readonly Regex Online = new(@"\b(youtube|google|spotify|the web|online|internet|amazon|flipkart|wikipedia|netflix|chatgpt)\b");

    static VoiceIntent? PcAction(string s)
    {
        // show the desktop / bring the windows back (before folders: "show desktop" isn't the Desktop folder)
        if (Rx(@"^(show|go to|take me to)( me)?( the)? desktop$|\bminimi[sz]e (everything|all( (the|my))?( windows| apps)?)$|^(hide|clear) (all|everything)( windows)?$|^show (my )?desktop$").IsMatch(s))
            return Call("show_desktop");
        if (Rx(@"^(restore|bring back|unminimi[sz]e)( all| my| the)* windows( back)?$|^bring (all |my |the )*windows back$|^(undo|cancel) show desktop$").IsMatch(s))
            return Call("restore_windows");
        if (Rx(@"^(what('s| is| are)|(what|which) (apps|windows|programs) are|show( me)? (my |the |all )*(open )?(windows|apps)( that are)?) ?(open|running)?( right now)?$|^list (my |the |all )*(open )?(windows|apps)$|^(what|which|how many) (apps|windows|programs) (are|do i have) (currently |now )?(open|running)( right( now)?| now| currently)?$").IsMatch(s))
            return Call("list_windows");

        // snap, minimize, maximize, restore one window
        var snap = Rx(@"^(snap|move|put|send|push)( (the|this|that|my))?( (?<app>.+?))?( window)?( to| on| over to)?( the)? (?<side>left|right)( side| half)?( of the screen)?$").Match(s);
        // "put chrome on the left and claude on the right", "minimize chrome and notepad": two windows, not one
        // called "chrome on the left side and claude" (2026-12-08). Left to the AI, or to the chain splitter.
        bool several(string app) => Rx(@"\b(and|then|also)\b|,").IsMatch(app);
        if (snap.Success && !several(snap.Groups["app"].Value)) return Call("snap_window", ("app", ThisWindow(snap.Groups["app"].Value)), ("side", snap.Groups["side"].Value));
        foreach (var (verb, tool) in new[] { (@"minimi[sz]e|hide", "minimize_window"), (@"maximi[sz]e", "maximize_window"), (@"restore|unminimi[sz]e", "restore_window") })
        {
            var m = Rx($@"^({verb})( (the|this|that|my))?( (?<app>.+?))?( window| app)?$").Match(s);
            if (m.Success && !Rx(@"\btabs?\b").IsMatch(s) && !several(m.Groups["app"].Value)) return Call(tool, ("app", ThisWindow(m.Groups["app"].Value)));
        }
        var big = Rx(@"^make (?<app>.+?) (full ?screen|bigger|full size|maximi[sz]ed)$").Match(s);
        if (big.Success) return Call("maximize_window", ("app", ThisWindow(big.Groups["app"].Value)));

        // M3: undo, lock / sleep / restart / shut down, and changes to one file or folder
        if (Rx(@"^(undo|reverse|revert)( (that|it|this|the last (thing|change|action|one)|what you (just )?did))?$|^(put|bring|get|move) (it|that|them) back$|^take that back$").IsMatch(s))
            return Call("undo_last");
        if (Rx(@"^lock( (the|my))?( (pc|computer|laptop|screen|system|windows|device))?$").IsMatch(s)) return Call("lock_pc");
        if (Rx(@"^((put|send)( the| my)? (pc|computer|laptop|system) to sleep|sleep( mode)?|go to sleep( mode)?)$").IsMatch(s)) return Call("sleep_pc");
        if (Rx(@"^(restart|reboot)( (the|my))?( (pc|computer|laptop|system|windows|device))?$").IsMatch(s)) return Call("restart_pc");
        if (Rx(@"^(shut ?down|shutdown)( (the|my))?( (pc|computer|laptop|system|windows|device))?$|^(power|turn|switch) off( the| my)? (pc|computer|laptop|system)$|^(power|turn|switch)( the| my)? (pc|computer|laptop|system) off$").IsMatch(s))
            return Call("shut_down_pc");
        if (ChangeAction(s) is { } change) return change;

        // newest download, recent files
        if (Rx(@"^(open|show)( me)?( my| the)? (last|latest|newest|most recent|recent) (download|downloaded file|file i downloaded|thing i downloaded)$|^open what i (just )?downloaded$").IsMatch(s))
            return Call("open_latest_download");
        if (Rx(@"^(show|open)( me)?( my| the)? (recent|recently used|last used|latest) (files|documents|items)$|^recent files$|^what (files )?did i (open|use) (recently|last)$").IsMatch(s))
            return Call("recent_files");

        // "open the edited folder in downloads", "open notes in my documents": look inside that folder
        var inside = Rx(@"^(open|show|go to|take me to|bring up)( me)?( my| the)? (?<name>.+?)(?<f> folder| directory)? (in|inside|from|under|within) (my |the )?(?<in>.+?)( folder| directory)?$").Match(s);
        if (inside.Success && KnownFolders.Find(inside.Groups["in"].Value) is not null && !Online.IsMatch(s))
        {
            string n = inside.Groups["name"].Value.Trim(), inDir = inside.Groups["in"].Value.Trim();
            if (inside.Groups["f"].Success) return Call("open_folder", ("folder", n), ("in", inDir));
            var fw = FileWords(n);
            return Call("open_file", ("name", fw?.Name ?? n), ("kind", fw?.Kind ?? ""), ("in", inDir));
        }

        // folders: known ones ("open downloads", "open my music folder", "open c drive"), then any folder by name
        var fold = Rx(@"^(open|show|go to|take me to|launch|bring up)( me)?(?<my> my| the)? (?<name>.+?)(?<f> folder| directory)?$").Match(s);
        if (fold.Success)
        {
            string name = fold.Groups["name"].Value.Trim();
            bool explicitFolder = fold.Groups["f"].Success || fold.Groups["my"].Value.Trim() == "my";
            if (KnownFolders.Find(name) is not null && (explicitFolder || !AmbiguousFolder.IsMatch(name)))
                return Call("open_folder", ("folder", name));
            if (fold.Groups["f"].Success && !Online.IsMatch(s)) return Call("open_folder", ("folder", name));
        }

        if (Online.IsMatch(s)) return null;

        // where is a file: open its folder with it selected
        var where = Rx(@"^(where is|where's|where are|where did i (save|put|keep)|show me where|show where|locate)( is)?( (my|the|a))? (?<rest>.+?)( is| are| saved| kept)?$").Match(s);
        if (where.Success && FileWords(where.Groups["rest"].Value) is { } wf)
            return Call("show_in_folder", ("name", wf.Name), ("kind", wf.Kind));

        // "order a pizza", "book me a cab to the airport": Bolt can't, and never pays for anything; the web page where the user can opens instead
        if (Rx(@"^order(?: me| us)? (?<q>(?!by\b|the (?:files|windows|list|items|photos)\b|of\b)[a-z0-9' ]+)$").Match(s) is { Success: true } order && !Rx(@"\b(?:by (?:name|date|size|type)|files?|folders?|alphabetical(?:ly)?)\b").IsMatch(s))
            return Google("order " + Rx(@"^(?:an? |some |the |my )").Replace(order.Groups["q"].Value, "") + (Rx(@" (?:from|near|online|on) ").IsMatch(s + " ") ? "" : " online"));
        if (Rx(@"^(?:book|reserve|get|call|find|hire)(?: me| us)? (?:an? |some |the |my |\d+ )?(?<q>(?:cab|taxi|auto|rickshaw|ride|uber|ola|flight|train|bus|hotel|movie|cinema|concert|plane)(?: (?:tickets?|room|seats?|ride|cab))?|(?:table|tickets?|room)(?= (?:at|for|in|to|from)\b))(?<r> (?:to|from|for|in|at|on|near) .+| tomorrow.*| tonight.*| now)?$").Match(s) is { Success: true } book)
            return Google("book " + book.Groups["q"].Value + book.Groups["r"].Value);
        // "find a flight to Delhi", "find cheap hotels in Goa": the web, not the files
        if (Rx(@"^(?:find|search for|look for|look up|show)(?: me)?(?: a| an| some| the| any)? (?<q>(?:cheap |cheapest |best |good |direct )*(?:flights?|hotels?|trains?|bus(?:es)?|tickets?|recipes?|jobs?|apartments?|rooms?|deals?)(?: (?:to|from|in|for|on|near|under|at|with) .+)?)$").Match(s) is { Success: true } net && !Rx(@"\b(?:pdf|file|files|document|folder|photo|photos|saved|download(?:s|ed)?)\b").IsMatch(s))
            return Google(net.Groups["q"].Value);

        // find files: "find my resume", "search for invoice pdf", "look for photos from goa"
        var find = Rx(@"^(?<v>find|search for|search|look for|look up)( all| me)?( (my|the|a|an|any))? (?<rest>.+)$").Match(s);
        if (find.Success && FileWords(find.Groups["rest"].Value) is { } ff &&
            (find.Groups["v"].Value == "find" || ff.Cue))
            return ff.Name.Length == 0 && ff.Kind.Length == 0 ? null : Call("find_files", ("name", ff.Name), ("kind", ff.Kind));

        // open a file: "open my resume pdf", "open the budget excel sheet", "open the file called notes"
        var of = Rx(@"^open( up)?( (my|the|that|a))? (?<rest>.+)$").Match(s);
        if (of.Success && FileWords(of.Groups["rest"].Value) is { Cue: true } fo && fo.Name.Length > 0
            && !Rx(@"\b(and|then) (take|open|close|play|write|type|search|find|show|send|read|make|print|tell|delete|move|copy|save|start|turn|click)\b").IsMatch(s))
            return Call("open_file", ("name", fo.Name), ("kind", fo.Kind));

        // switch to an open app ("switch to chrome", "go back to word"); "go to X" for sites was handled before
        var sw = Rx(@"^(switch|swap|change|go back|jump|move|go|flip) (back )?to( the| my)? (?<app>.+?)( window| app)?$").Match(s);
        if (sw.Success && !Rx(@"\b(tab|page|site|website|folder)\b").IsMatch(s))
            return Call("switch_to", ("app", sw.Groups["app"].Value));

        return null;
    }

    /// <summary>A name that is only a pronoun ("it", "that file"): no name to look for, so the AI asks which one.</summary>
    static bool Pronoun(string n) => Rx(@"^(it|this|that|these|those|them|this one|that one|the file|the folder|this file|that file|this folder|that folder|everything|all|all of them|all files|all my files)$").IsMatch(n.Trim());

    /// <summary>
    /// "delete the old resume from downloads", "rename notes to class notes", "move the invoice pdf to documents",
    /// "copy photos folder to desktop", "make a folder called taxes in documents". One named item; "it" goes to the AI.
    /// </summary>
    static VoiceIntent? ChangeAction(string s)
    {
        // "rename X to Y and then move it to Z": several steps, left to the AI (a rename to "Y and then move…" must never happen)
        if (Rx(@"\b(and|then|also|after that)\b|,").IsMatch(s)) return null;
        (string Name, string Kind, string What) Item(string raw, bool folder)
        {
            var fw = FileWords(raw);
            // "delete the file taxes": the word itself isn't part of the name
            if (Rx(@"^(?<w>file|folder|document)s? (called |named )?(?=\S)(?!(called|named)$)").Match(raw) is { Success: true } said) { raw = raw[said.Length..]; folder |= said.Groups["w"].Value == "folder"; fw = FileWords(raw); if (!folder && said.Groups["w"].Value == "file") return (fw?.Name is { Length: > 0 } x ? x : raw.Trim(), fw?.Kind ?? "", "file"); }
            string what = folder ? "folder" : Rx(@"\bfiles?\b").IsMatch(raw) || (fw?.Kind.Length ?? 0) > 0 ? "file" : "";
            return (fw?.Name is { Length: > 0 } n ? n : raw.Trim(), fw?.Kind ?? "", what);
        }

        var mk = Rx(@"^(make|create|add|new)( me)?( a)?( new)? folder( (called|named))? (?<n>.+?)( (in|on|inside) (my |the )?(?<in>.+?))?$").Match(s);
        if (mk.Success) return Call("create_folder", ("name", mk.Groups["n"].Value), ("in", mk.Groups["in"].Value));

        var del = Rx(@"^(delete|remove|trash|recycle|bin|throw away|throw out|get rid of)( (the|my|that|this))? (?<n>.+?)(?<f> folder)?( (from|in) (my |the )?(?<in>.+?)( folder)?)?$").Match(s);
        if (del.Success && !Rx(@"\b(tab|tabs|note|notes|timer|history)\b").IsMatch(s))
        {
            string n = del.Groups["n"].Value;
            if (Rx(@"^(everything|all|all (the |my )?(files|stuff))$").IsMatch(n)) return Call("recycle_item", ("name", "everything"));   // refused: one at a time
            if (Pronoun(n)) return null;
            var (name, kind, what) = Item(n, del.Groups["f"].Success);
            return Call("recycle_item", ("name", name), ("kind", kind), ("what", what), ("in", del.Groups["in"].Value));
        }

        var ren = Rx(@"^(rename|call)( (the|my|that|this))? (?<n>.+?)(?<f> folder)? (to|as) (?<to>.+)$").Match(s);
        if (ren.Success && !Pronoun(ren.Groups["n"].Value))
        {
            var (name, kind, what) = Item(ren.Groups["n"].Value, ren.Groups["f"].Success);
            return Call("rename_item", ("name", name), ("to", ren.Groups["to"].Value), ("kind", kind), ("what", what));
        }

        var mv = Rx(@"^(?<v>move|copy|put)( (the|my|that|this))? (?<n>.+?)(?<f> folder)? (to|into|in|inside) (my |the )?(?<to>.+?)( folder)?$").Match(s);
        if (mv.Success && !Pronoun(mv.Groups["n"].Value) && !Pronoun(mv.Groups["to"].Value) &&!Rx(@"^(left|right|the left|the right|front|back|clipboard|the clipboard)$").IsMatch(mv.Groups["to"].Value))
        {
            var (name, kind, what) = Item(mv.Groups["n"].Value, mv.Groups["f"].Success);
            return Call(mv.Groups["v"].Value == "copy" ? "copy_item" : "move_item", ("name", name), ("to", mv.Groups["to"].Value), ("kind", kind), ("what", what));
        }
        return null;
    }

    /// <summary>"it", "this", "the window" → "" (the window in front); an app name stays.</summary>
    static string ThisWindow(string app) => Rx(@"^(it|this|that|window|this window|the window|current window|the current window)?$").IsMatch(app.Trim()) ? "" : app.Trim();

    /// <summary>
    /// "resume pdf" → (resume, pdf); "photos from goa" → (goa, picture); "file called notes" → (notes, ""). Cue is
    /// true when the words clearly mean a file (a file type, "file", "document", "called", "on my pc").
    /// </summary>
    static (string Name, string Kind, bool Cue)? FileWords(string rest)
    {
        string r = rest.Trim();
        bool cue = false;
        var place = Rx(@"\s+(on|in|from) (my|this|the) (pc|computer|laptop|files|drive|system|downloads|documents|desktop)$");
        if (place.IsMatch(r)) { r = place.Replace(r, ""); cue = true; }
        string kind = "";
        var called = Rx(@"^(?<k>.+?)\s+(called|named|with the name|titled)\s+(?<n>.+)$").Match(r);
        if (called.Success)
        {
            kind = FileIndex.KindOf(Rx(@"\b(file|files|document|documents)\b").Replace(called.Groups["k"].Value, "").Trim()) ?? "";
            return (called.Groups["n"].Value.Trim(), kind, true);
        }
        // a type at the end ("resume pdf", "budget excel sheet") or the start ("photos from goa", "pdfs about tax")
        var tail = Rx(@"^(?<n>.*?)\s*\b(?<k>pdfs?|word (files?|documents?)|word|excel( (files?|sheets?))?|spreadsheets?|sheets?|csv|powerpoints?|presentations?|ppts?|slides|text files?|txt|zips?( files?)?|archives?|photos?|pictures?|images?|pics|screenshots?|pngs?|jpe?gs?|videos?|movies?|clips?|mp4s?|songs?|music|audio|mp3s?|documents?|docs?)( files?)?$").Match(r);
        var head = Rx(@"^(?<k>pdfs?|photos?|pictures?|images?|videos?|songs?|screenshots?|presentations?|spreadsheets?|documents?)\s+(of|from|about|with|for)\s+(?<n>.+)$").Match(r);
        if (head.Success) { kind = KindOf(head.Groups["k"].Value); r = head.Groups["n"].Value; cue = true; }
        else if (tail.Success) { kind = KindOf(tail.Groups["k"].Value); r = tail.Groups["n"].Value; cue = true; }
        var files = Rx(@"\s*\b(files?|folder)$");
        if (files.IsMatch(r) && !r.EndsWith("folder")) { r = files.Replace(r, ""); cue = true; }
        if (Rx(@"^(files?|documents?)$").IsMatch(r)) { r = ""; cue = true; }
        r = Rx(@"^(my|the|a|an|all|any|some)\s+").Replace(r.Trim(), "");
        return (r.Trim(), kind, cue);

        static string KindOf(string word)
        {
            string w = Rx(@"\s+(files?|sheets?|documents?)$").Replace(word, "").Trim();
            return FileIndex.KindOf(w) ?? FileIndex.KindOf(word) ?? (Rx(@"^docs?$").IsMatch(w) ? "document" : "");
        }
    }
}
