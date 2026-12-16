using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows.Automation;
using Serilog;

namespace Bolt.Shell.Sense;

/// <summary>
/// "Play X on Spotify" with no account login or API key: opens the Spotify app's search for X, then presses the Play
/// button of the top result through Windows UI Automation (the accessibility interface screen readers use; no mouse
/// or keyboard input is sent). Read from Spotify 1.2 on 2026-12-07: the page's "Search results" data grid lists the
/// top result first, and that row has a button named "Play". The player bar's own "Play" sits outside the grid and
/// is never pressed.
/// </summary>
public static class SpotifyPlay
{
    public static bool Installed => Microsoft.Win32.Registry.ClassesRoot.OpenSubKey("spotify") is not null;

    /// <summary>
    /// Opens the search and presses Play on the top result once results for this query are on screen.
    /// Returns what was played (the row's name, e.g. "Justin Bieber"), or null with the reason.
    /// </summary>
    public static async Task<(string? Played, string Why)> SearchAndPlay(string query, TimeSpan wait)
    {
        // Hidden in the tray or minimized, Spotify ignores the search link and draws nothing (seen 2026-12-07),
        // so its window is shown first.
        bool shown = Show(FindWindow());
        if (shown) await Task.Delay(700);
        if (!OpenSearch(query)) return (null, "Windows refused the Spotify link");
        bool resent = false;

        var words = Words(query);
        var clock = Stopwatch.StartNew();
        string last = "Spotify didn't open";
        // Spotify needs a moment to draw the results, and it only builds its accessibility tree once asked,
        // so this looks a few times (every 0.4 s, at most `wait`) rather than once.
        while (clock.Elapsed < wait)
        {
            await Task.Delay(400);
            var win = FindWindow();
            if (win == IntPtr.Zero) { last = "Spotify's window isn't open"; continue; }
            if (!shown && Show(win))   // Spotify was just starting: its window appeared hidden
            {
                shown = true; await Task.Delay(700); OpenSearch(query); continue;
            }
            if (!resent && clock.Elapsed > TimeSpan.FromSeconds(5) && last == "Spotify's search page didn't appear")
            {
                resent = true; OpenSearch(query);   // the first link can land before Spotify is ready for it
                Log.Information("Spotify: search page not there after 5 s, sent the link again");
            }
            var (played, why) = await Task.Run(() => TryPress(win, words));
            if (played is not null)
            {
                Log.Information("Spotify: pressed Play on {Row} after {Ms} ms", played, clock.ElapsedMilliseconds);
                return (played, "");
            }
            last = why;
        }
        Log.Information("Spotify: gave up after {Ms} ms ({Why})", clock.ElapsedMilliseconds, last);
        return (null, last);
    }

    /// <summary>"Search for peaches+justin+bieber | Spotify" is the page for exactly "peaches justin bieber".</summary>
    static bool SameWords(string pageName, string[] words)
    {
        var page = Words(Uri.UnescapeDataString(pageName)).Except(["search", "for", "spotify"]).ToHashSet();
        return page.SetEquals(words.Except(["search", "for", "spotify"]));
    }

    static string[] Words(string s) =>
        s.ToLowerInvariant().Split([' ', '+', ',', '\'', '-'], StringSplitOptions.RemoveEmptyEntries).Where(w => w.Length >= 2).ToArray();

    static bool OpenSearch(string query)
    {
        try { Process.Start(new ProcessStartInfo("spotify:search:" + Uri.EscapeDataString(query)) { UseShellExecute = true })?.Dispose(); return true; }
        catch (Exception ex) { Log.Warning(ex, "Spotify: couldn't open the search"); return false; }
    }

    /// <summary>Shows Spotify's window if it is hidden or minimized. True if it had to.</summary>
    static bool Show(IntPtr win)
    {
        if (win == IntPtr.Zero || (IsWindowVisible(win) && !IsIconic(win))) return false;
        ShowWindow(win, IsIconic(win) ? SW_RESTORE : SW_SHOW);
        WindowFront.Activate(win);
        Log.Information("Spotify: its window was hidden or minimized, showed it");
        return true;
    }

    /// <summary>
    /// Spotify's main window, even while hidden in the tray (Process.MainWindowHandle skips hidden windows): the
    /// top-level Chromium window of a Spotify process that has a title.
    /// </summary>
    static IntPtr FindWindow()
    {
        var pids = Process.GetProcessesByName("Spotify").Select(p => { using (p) return (uint)p.Id; }).ToHashSet();
        if (pids.Count == 0) return IntPtr.Zero;
        IntPtr found = IntPtr.Zero;
        EnumWindows((h, _) =>
        {
            GetWindowThreadProcessId(h, out uint pid);
            if (!pids.Contains(pid) || GetWindowTextLength(h) == 0) return true;
            var cls = new StringBuilder(64);
            GetClassName(h, cls, cls.Capacity);
            if (!cls.ToString().StartsWith("Chrome_WidgetWin", StringComparison.Ordinal)) return true;
            found = h;
            return false;
        }, IntPtr.Zero);
        return found;
    }

    static (string? Played, string Why) TryPress(IntPtr win, string[] words)
    {
        try
        {
            var root = AutomationElement.FromHandle(win);

            // The page's main area is a group named "Search for justin+bieber | Spotify" (the document around it takes
            // the playing song's name, and also holds Your Library, whose grid must never be used). Only the page for
            // *this* query counts, never older results. Its first grid is the results, top result first; a header
            // row with no buttons may come before it.
            var main = root.FindAll(TreeScope.Descendants, new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Group))
                           .Cast<AutomationElement>()
                           .FirstOrDefault(g => { var n = g.Current.Name; return n.Contains('|') && SameWords(n, words); });
            if (main is null) return (null, "Spotify's search page didn't appear");
            var grid = main.FindFirst(TreeScope.Descendants, new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.DataGrid));
            if (grid is null) return (null, "No results yet");

            foreach (AutomationElement row in grid.FindAll(TreeScope.Children, new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.DataItem)))
            {
                var buttons = row.FindAll(TreeScope.Descendants, new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Button))
                                 .Cast<AutomationElement>().ToList();
                if (buttons.Count == 0) continue;   // header
                var play = buttons.FirstOrDefault(b => b.Current.Name == "Play")
                           ?? buttons.FirstOrDefault(b => b.Current.Name.StartsWith("Play ", StringComparison.Ordinal));
                if (play is null || !play.TryGetCurrentPattern(InvokePattern.Pattern, out var inv)) return (null, "The top result has no Play button");
                ((InvokePattern)inv).Invoke();
                return (row.Current.Name, "");
            }
            return (null, "No results yet");
        }
        catch (ElementNotAvailableException) { return (null, "Spotify redrew the page"); }
        catch (Exception ex) { Log.Debug(ex, "Spotify: UI Automation failed"); return (null, "Couldn't read Spotify's window"); }
    }

    const int SW_SHOW = 5, SW_RESTORE = 9;
    delegate bool EnumProc(IntPtr h, IntPtr l);
    [DllImport("user32")] static extern bool EnumWindows(EnumProc proc, IntPtr l);
    [DllImport("user32")] static extern uint GetWindowThreadProcessId(IntPtr h, out uint pid);
    [DllImport("user32")] static extern int GetWindowTextLength(IntPtr h);
    [DllImport("user32", CharSet = CharSet.Unicode)] static extern int GetClassName(IntPtr h, StringBuilder s, int max);
    [DllImport("user32")] static extern bool IsWindowVisible(IntPtr h);
    [DllImport("user32")] static extern bool IsIconic(IntPtr h);
    [DllImport("user32")] static extern bool ShowWindow(IntPtr h, int cmd);
}
