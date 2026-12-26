using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using Bolt.Shell.Core;
using Serilog;
using Windows.UI.Notifications;
using Windows.UI.Notifications.Management;

namespace Bolt.Shell.Sense;

/// <summary>
/// Notifications from other apps, through Windows' notification listener. Windows only allows this for an app with
/// package identity (the development package, see Package/AppxManifest.xml) and only after the user says yes in
/// Windows' own permission prompt. Event-driven: NotificationChanged fires as notifications arrive.
/// - Grouping: a second notification from the same app while its card is up updates the card ("+1").
/// - History: the last 50, in memory only (gone when Bolt closes).
/// - Do Not Disturb and muted apps: nothing pops; DND still keeps history, muted apps are dropped entirely.
/// - Previews: sensitive-looking text (one-time codes, passwords, bank alerts) is replaced with "Preview hidden".
/// </summary>
public sealed class NotifySense : ISenseSource
{
    public string Name => "Notifications";

    /// <summary>Newest first. Read on the UI thread.</summary>
    public static IReadOnlyList<NotifyItem> History { get { lock (Gate) return _history.ToList(); } }
    public static event Action? HistoryChanged;
    /// <summary>Every notification Bolt reads, also during Do Not Disturb (Bolt Watch matches on it).</summary>
    public static event Action<NotifyItem>? Arrived;
    /// <summary>Why notifications aren't showing, if they aren't (shown in Settings).</summary>
    static string _status = "Not started";
    /// <summary>"On", or why not. While Bolt listens, Windows' own switch is read each time: the user can turn it on or off at any moment.</summary>
    public static string Status
    {
        get => _status != "On" ? _status : WindowsNotificationsOff()
            ? "Listening, but notifications are turned off in Windows (Settings › System › Notifications), so apps send none" : "On";
        private set => _status = value;
    }

    static readonly object Gate = new();
    static readonly List<NotifyItem> _history = new();
    const int MaxHistory = 50;

    readonly SettingsStore _settings;
    Action<SenseEvent>? _raise;
    UserNotificationListener? _listener;
    bool _hooked;
    string _lastApp = ""; long _lastTs; int _groupCount;
    readonly Dictionary<string, Artwork?> _icons = new();

    public NotifySense(SettingsStore settings) => _settings = settings;

    [DllImport("kernel32", CharSet = CharSet.Unicode)]
    static extern int GetCurrentPackageFullName(ref int length, System.Text.StringBuilder? name);

    /// <summary>True when Bolt runs with package identity (launched from its development package).</summary>
    public static bool IsPackaged
    {
        get { int len = 0; return GetCurrentPackageFullName(ref len, null) != 15700 /* APPMODEL_ERROR_NO_PACKAGE */; }
    }

    public void Start(Action<SenseEvent> raise)
    {
        _raise = raise;
        if (!IsPackaged)
        {
            Status = "Not in this version yet: Windows only shares notifications with apps installed as a signed package";
            Log.Information("Notifications: not available ({Why})", Status);
            return;
        }
        _ = StartAsync();
    }

    async Task StartAsync()
    {
        try
        {
            _listener = UserNotificationListener.Current;
            // Windows shows its own "let Bolt access your notifications?" prompt the first time; only the user can answer it
            var access = await _listener.RequestAccessAsync();
            if (access != UserNotificationListenerAccessStatus.Allowed)
            {
                Status = access == UserNotificationListenerAccessStatus.Denied
                    ? "Access denied: allow it in Windows Settings › Privacy & security › Notifications"
                    : "Waiting for permission";
                Log.Information("Notifications: access {Access}", access);
                return;
            }
            // one read at start (not a poll): confirms access works and how many are waiting in Windows' notification centre
            try { var existing = await _listener.GetNotificationsAsync(NotificationKinds.Toast); Log.Information("Notifications: {Count} already in the notification centre", existing.Count); }
            catch (Exception ex) { Log.Information("Notifications: couldn't read the notification centre: {Msg}", ex.Message); }
            _listener.NotificationChanged += OnChanged;
            _hooked = true;
            Status = "On";
            Log.Information("Notifications: listening (event-driven){Off}", Status == "On" ? "" : "; Windows notifications are turned off");
        }
        catch (Exception ex)
        {
            Status = $"Unavailable: {ex.Message}";
            Log.Warning(ex, "Notifications: listener unavailable");
        }
    }

    void OnChanged(UserNotificationListener sender, UserNotificationChangedEventArgs e)
    {
        if (e.ChangeKind != UserNotificationChangedKind.Added) return;
        long ts = SenseClock.Now;
        _ = HandleAsync(sender, e.UserNotificationId, ts);
    }

    async Task HandleAsync(UserNotificationListener l, uint id, long ts)
    {
        try
        {
            var n = l.GetNotification(id);
            if (n is null) return;
            var s = _settings.Current;
            string app = "", appId = "";
            try { app = n.AppInfo.DisplayInfo.DisplayName; appId = n.AppInfo.AppUserModelId; } catch { }
            if (app.Length == 0) app = "Notification";
            if (s.MutedApps.Contains(app, StringComparer.OrdinalIgnoreCase)) { Log.Debug("Notification from muted app {App} dropped", app); return; }

            var texts = n.Notification.Visual?.GetBinding(KnownNotificationBindings.ToastGeneric)?.GetTextElements()
                .Select(t => t.Text?.Trim() ?? "").Where(t => t.Length > 0).ToList() ?? [];
            string title = texts.Count > 0 ? texts[0] : app;
            string body = string.Join(" · ", texts.Skip(1));
            bool hide = s.NotifyPreviews switch
            {
                PreviewMode.HideAll => true,
                PreviewMode.HideSensitive => IsSensitive(title + " " + body),
                _ => false,
            };
            if (hide) body = "Preview hidden";

            var icon = await IconAsync(n, app);
            var item = new NotifyItem(id, DateTime.Now, appId, app, title, body, hide, icon);
            lock (Gate)
            {
                _history.Insert(0, item);
                if (_history.Count > MaxHistory) _history.RemoveAt(_history.Count - 1);
            }
            HistoryChanged?.Invoke();
            Log.Information("Notification from {App}{Hidden}", app, hide ? " (preview hidden)" : "");
            try { Arrived?.Invoke(item); } catch (Exception ex) { Log.Warning(ex, "A notification watcher failed"); }

            if (s.DoNotDisturb) return;
            MessageSound.Arrived(app, s);
            // same app again within a few seconds: update the card it already has, with a count
            bool group = app == _lastApp && (ts - _lastTs) < System.Diagnostics.Stopwatch.Frequency * 6;
            _groupCount = group ? _groupCount + 1 : 0;
            _lastApp = app; _lastTs = ts;
            _raise?.Invoke(new SenseEvent(Name, IslandContent.ForNotification(item, _groupCount), TimeSpan.FromSeconds(5), ts, $"Notification: {app}"));
        }
        catch (Exception ex) { Log.Warning(ex, "Notification could not be read"); }
    }

    async Task<Artwork?> IconAsync(UserNotification n, string app)
    {
        lock (_icons) if (_icons.TryGetValue(app, out var hit)) return hit;
        Artwork? icon = null;
        try { icon = await MediaSense.DecodeAsync(n.AppInfo.DisplayInfo.GetLogo(new Windows.Foundation.Size(64, 64)), 64); }
        catch (Exception ex) { Log.Debug(ex, "No icon for {App}", app); }
        if (icon is not null) icon = icon with { Version = 1_000_000 + Math.Abs(app.GetHashCode() % 1_000_000) };
        lock (_icons) _icons[app] = icon;
        return icon;
    }

    // one-time codes, passwords, banking alerts. Errs on the side of hiding.
    static readonly Regex Secretish = new(
        @"\b(otp|one[- ]time|verification|verify|passcode|password|pin|2fa|two[- ]factor|security code|login code|auth(entication)? code|sign[- ]in code)\b",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);
    static readonly Regex Banking = new(
        @"\b(debited|credited|a/c|acct|account no|card ending|upi|transaction|txn|balance|bank)\b",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);
    static readonly Regex Code = new(@"\b\d{4,8}\b", RegexOptions.Compiled);

    public static bool IsSensitive(string text) =>
        (Secretish.IsMatch(text) && (Code.IsMatch(text) || text.Contains("code", StringComparison.OrdinalIgnoreCase)))
        || Banking.IsMatch(text)
        || Regex.IsMatch(text, @"\b(otp|code)\b\D{0,20}\d{4,8}\b", RegexOptions.IgnoreCase);

    /// <summary>Windows' master switch (Settings › System › Notifications). When off, apps' notifications never arrive.</summary>
    static bool WindowsNotificationsOff()
    {
        try
        {
            using var k = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\PushNotifications");
            return k?.GetValue("ToastEnabled") is int v && v == 0;
        }
        catch { return false; }
    }

    public static void ClearHistory()
    {
        lock (Gate) _history.Clear();
        HistoryChanged?.Invoke();
    }

    public void Dispose()
    {
        if (_listener is not null && _hooked) { try { _listener.NotificationChanged -= OnChanged; } catch { } }
        Status = "Off";
    }
}
