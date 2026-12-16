using System.Diagnostics;
using Bolt.Shell.Core;
using Serilog;
using Windows.Graphics.Imaging;
using Windows.Media.Control;
using Windows.Storage.Streams;
using Session = Windows.Media.Control.GlobalSystemMediaTransportControlsSession;
using Manager = Windows.Media.Control.GlobalSystemMediaTransportControlsSessionManager;
using PlaybackStatus = Windows.Media.Control.GlobalSystemMediaTransportControlsSessionPlaybackStatus;

namespace Bolt.Shell.Sense;

/// <summary>
/// Now playing from any app that publishes to Windows media controls (GSMTC): Spotify, browsers, VLC, Media Player…
/// Fully event-driven: sessions added/removed, current session changed, media properties, playback info and timeline
/// changes. The followed session is the one that most recently started playing, unless you picked one on the island.
/// Nothing leaves the PC: titles and artwork are only drawn on the island.
/// </summary>
public sealed class MediaSense : IDisposable
{
    const int ArtSize = 96;

    readonly Action<MediaInfo?> _changed;
    Manager? _mgr;
    readonly Dictionary<Session, string> _hooked = new();
    readonly object _gate = new();
    Session? _current;
    string? _pinnedId;                // session the user picked on the island
    MediaInfo? _last;
    Artwork? _art; string _artKey = "", _itemKey = ""; int _artVersion; ulong _artHash;
    readonly AudioMeter? _meter;
    readonly AudioSessions? _sessions;
    readonly VlcSource? _vlc;
    bool _onVlc;                      // following VLC (not a Windows media session)
    const string VlcId = "vlc";
    volatile bool _disposed;

    public MediaSense(Action<MediaInfo?> changed)
    {
        _changed = changed;
        // Core Audio objects are created on a pool (MTA) thread so the renderer can read the meter without a proxy
        try { _meter = Task.Run(() => new AudioMeter()).Result; _meter.DeviceChanged += () => { AudioSpectrum.Instance.DeviceChanged(); Publish(); }; }
        catch (Exception ex) { Log.Information("Audio level meter unavailable: {Msg}", ex.Message); }
        try
        {
            _sessions = AudioSessions.Create();
            if (_meter is not null) _meter.DeviceChanged += () => { try { _sessions.Bind(); } catch (Exception ex) { Log.Warning(ex, "Audio sessions rebind failed"); } };
        }
        catch (Exception ex) { Log.Information("Audio sessions unavailable: {Msg}", ex.Message); }
        try { _vlc = new VlcSource(_sessions); _vlc.Changed += OnVlc; }
        catch (Exception ex) { Log.Information("VLC watch unavailable: {Msg}", ex.Message); }
        _ = StartAsync();
        if (_vlc?.Available == true) OnVlc();
    }

    async Task StartAsync()
    {
        try
        {
            _mgr = await Manager.RequestAsync();
            _mgr.SessionsChanged += (_, _) => Rebind();
            _mgr.CurrentSessionChanged += (_, _) => Rebind();
            Rebind();
            Log.Information("Media sense: {Count} session(s){Now}", _hooked.Count, _last is { } m ? $", {m.App}: {(m.Playing ? "playing" : "paused")}" : "");
        }
        catch (Exception ex) { Log.Warning(ex, "Windows media sessions unavailable"); }
    }

    /// <summary>Hook every session (so a session that starts playing can take over) and pick the one to follow.</summary>
    void Rebind()
    {
        if (_mgr is null || _disposed) return;
        List<Session> sessions;
        try { sessions = _mgr.GetSessions().ToList(); } catch { return; }
        lock (_gate)
        {
            foreach (var gone in _hooked.Keys.Where(s => !sessions.Contains(s)).ToList())
            {
                Unhook(gone);
                _hooked.Remove(gone);
                _wasPlaying.Remove(gone);
            }
            foreach (var s in sessions.Where(s => !_hooked.ContainsKey(s)))
            {
                s.PlaybackInfoChanged += OnPlayback;
                s.MediaPropertiesChanged += OnProps;
                s.TimelinePropertiesChanged += OnTimeline;
                _hooked[s] = s.SourceAppUserModelId;
                _wasPlaying[s] = IsPlaying(s);
                Log.Information("Media session added: {Aumid}", s.SourceAppUserModelId);
            }
            if (_pinnedId is not null && _pinnedId != VlcId && !sessions.Any(s => s.SourceAppUserModelId == _pinnedId)) _pinnedId = null;
            _current = Choose(sessions);
        }
        _ = RefreshAsync();
    }

    void Unhook(Session s)
    {
        try
        {
            s.PlaybackInfoChanged -= OnPlayback;
            s.MediaPropertiesChanged -= OnProps;
            s.TimelinePropertiesChanged -= OnTimeline;
        }
        catch { }
    }

    Session? Choose(List<Session> sessions)
    {
        if (_pinnedId is not null && sessions.FirstOrDefault(s => s.SourceAppUserModelId == _pinnedId) is { } pinned) return pinned;
        if (_current is not null && sessions.Contains(_current) && IsPlaying(_current)) return _current;
        return sessions.FirstOrDefault(IsPlaying) ?? (_current is not null && sessions.Contains(_current) ? _current : null)
            ?? _mgr?.GetCurrentSession() ?? sessions.FirstOrDefault();
    }

    static bool IsPlaying(Session s)
    {
        try { return s.GetPlaybackInfo()?.PlaybackStatus == PlaybackStatus.Playing; } catch { return false; }
    }

    bool CurrentPlaying() => _onVlc ? _vlc?.Playing == true : _current is not null && IsPlaying(_current);

    readonly Dictionary<Session, bool> _wasPlaying = new();

    void OnPlayback(Session s, PlaybackInfoChangedEventArgs e)
    {
        bool props;
        lock (_gate)
        {
            bool playing = IsPlaying(s);
            bool started = playing && !(_wasPlaying.TryGetValue(s, out bool was) && was);
            _wasPlaying[s] = playing;
            bool followed = s == _current && !_onVlc;
            // a player that just started takes the island (the one already playing moves to the bubble);
            // an explicit pick holds until that player pauses
            if (!followed && started && (_pinnedId is null || !CurrentPlaying()))
            {
                _pinnedId = null; _onVlc = false;
                _current = s;
                followed = true;
            }
            else if (!followed)
            {
                if (s != _second && !playing) return;   // a paused player that isn't shown changes nothing
                _secDirty = true;
            }
            // the followed player paused while another keeps playing: the playing one takes the island
            if (followed && !playing && _hooked.Keys.FirstOrDefault(x => x != s && IsPlaying(x)) is { } other)
            {
                _pinnedId = null; _current = other;
            }
            props = followed;
        }
        _ = RefreshAsync(propsToo: props);
    }

    void OnVlc()
    {
        lock (_gate)
        {
            var v = _vlc!;
            if (!_onVlc && v.Playing && (_pinnedId is null || !CurrentPlaying())) { _onVlc = true; _pinnedId = null; }
            else if (_onVlc && !v.Available) { _onVlc = false; if (_pinnedId == VlcId) _pinnedId = null; }
            else if (!_onVlc) { _secDirty = true; }
        }
        _ = RefreshAsync();
    }

    int SessionCount() { lock (_gate) return _hooked.Count + (_vlc?.Available == true ? 1 : 0); }

    void OnProps(Session s, MediaPropertiesChangedEventArgs e)
    {
        if (s == _current && !_onVlc) _ = RefreshAsync();
        else if (s == _second) { _secDirty = true; _ = RefreshAsync(propsToo: false); }
    }
    void OnTimeline(Session s, TimelinePropertiesChangedEventArgs e) { if (s == _current && !_onVlc) _ = RefreshAsync(propsToo: false); }

    // ------------------------------------------------------------------ snapshot
    string _title = "", _artist = "";
    readonly SemaphoreSlim _refresh = new(1, 1);

    async Task RefreshAsync(bool propsToo = true)
    {
        if (_disposed) return;
        await _refresh.WaitAsync();
        try
        {
            if (_onVlc && _vlc is { Available: true } v)
            {
                Set(new MediaInfo(VlcId, "VLC", v.Title, "", v.Playing, TimeSpan.Zero, TimeSpan.Zero, Stopwatch.GetTimestamp(), 1,
                    true, true, true, false, null, SessionCount(), _meter?.DeviceName ?? "") { Other = await SecondAsync() });
                return;
            }
            var s = _current;
            if (s is null) { _title = _artist = ""; _art = null; _itemKey = ""; _artHash = 0; _second = null; Set(null); return; }
            if (propsToo)
            {
                try
                {
                    var p = await s.TryGetMediaPropertiesAsync();
                    _title = p?.Title ?? ""; _artist = p?.Artist ?? "";
                    if (string.IsNullOrEmpty(_artist)) _artist = p?.AlbumArtist ?? "";
                    // Browsers first send a placeholder (Chrome's own logo) and the real thumbnail once it has
                    // downloaded, under the same title. So the thumbnail is decoded on every properties change and
                    // re-checked a few seconds into each new item; the art is replaced whenever the image differs.
                    string key = $"{s.SourceAppUserModelId}|{_title}|{_artist}|{p?.AlbumTitle}";
                    bool newItem = key != _itemKey;
                    if (newItem) { _itemKey = key; _art = null; _artHash = 0; RecheckArt(key); }
                    var art = p?.Thumbnail is { } thumb ? await DecodeAsync(thumb) : null;
                    if (art is not null && art.Hash != _artHash)
                    {
                        _art = art with { Version = Interlocked.Increment(ref _artVersion) };
                        _artHash = art.Hash;
                        Log.Information("Media: {App} \"{Title}\" artwork {What}", AppName(s.SourceAppUserModelId), _title, newItem ? "loaded" : "updated");
                    }
                    else if (newItem && art is null)
                        Log.Information("Media: {App} \"{Title}\" has no artwork yet", AppName(s.SourceAppUserModelId), _title);
                }
                catch (Exception ex) { Log.Debug(ex, "Media properties unavailable"); }
            }
            var snap = Snapshot(s);
            Set(snap is null ? null : snap with { Other = await SecondAsync() });
        }
        finally { _refresh.Release(); }
    }

    // ------------------------------------------------------------------ second player
    Session? _second; bool _secVlc;
    volatile bool _secDirty;
    MediaInfo? _secInfo;
    string _secKey = "";

    /// <summary>
    /// Another player that is playing at the same time as the followed one (most recent first is the followed one, so
    /// this is the one that was already playing). Its title and artwork are read only when it changes.
    /// </summary>
    async Task<MediaInfo?> SecondAsync()
    {
        Session? cand = null; bool vlc = false;
        lock (_gate)
        {
            if (!_onVlc && _vlc?.Playing == true) vlc = true;
            else cand = _hooked.Keys.FirstOrDefault(x => (x != _current || _onVlc) && IsPlaying(x));
        }
        if (vlc)
        {
            _second = null; _secVlc = true;
            return new MediaInfo(VlcId, "VLC", _vlc!.Title, "", true, TimeSpan.Zero, TimeSpan.Zero, 0, 1, true, true, true, false, null, 0, "");
        }
        _secVlc = false;
        if (cand is null) { _second = null; _secInfo = null; _secKey = ""; return null; }
        if (cand != _second || _secDirty || _secInfo is null)
        {
            _second = cand; _secDirty = false;
            string app = AppName(cand.SourceAppUserModelId), title = "", artist = "";
            Artwork? art = _secInfo?.SessionId == cand.SourceAppUserModelId ? _secInfo.Art : null;
            try
            {
                var p = await cand.TryGetMediaPropertiesAsync();
                title = p?.Title ?? ""; artist = string.IsNullOrEmpty(p?.Artist) ? p?.AlbumArtist ?? "" : p!.Artist;
                string key = $"{cand.SourceAppUserModelId}|{title}|{artist}";
                if (p?.Thumbnail is { } thumb && await DecodeAsync(thumb) is { } a && (key != _secKey || art is null || a.Hash != art.Hash))
                    art = a with { Version = Interlocked.Increment(ref _artVersion) };
                else if (key != _secKey && p?.Thumbnail is null) art = null;
                if (key != _secKey) Log.Information("Media: second player {App} \"{Title}\"", app, title);
                _secKey = key;
            }
            catch (Exception ex) { Log.Debug(ex, "Second player properties unavailable"); }
            _secInfo = new MediaInfo(cand.SourceAppUserModelId, app, title, artist, true, TimeSpan.Zero, TimeSpan.Zero, 0, 1,
                true, true, true, false, art, 0, "");
        }
        return _secInfo;
    }

    /// <summary>Swap: follow the player in the bubble (the followed one moves into the bubble).</summary>
    public void SwapToSecond()
    {
        lock (_gate)
        {
            if (_secVlc) { _onVlc = true; _pinnedId = VlcId; }
            else if (_second is { } s) { _onVlc = false; _current = s; _pinnedId = s.SourceAppUserModelId; }
            else return;
            _secDirty = true;
        }
        Log.Information("Media: swapped to the second player");
        _ = RefreshAsync();
    }

    /// <summary>Re-read the properties 1.5 s and 4 s into a new item, in case the app swaps in better artwork.</summary>
    void RecheckArt(string key)
    {
        foreach (var delay in new[] { 1.5, 4.0 })
            _ = Task.Delay(TimeSpan.FromSeconds(delay)).ContinueWith(_ => { if (!_disposed && _itemKey == key) _ = RefreshAsync(); });
    }

    MediaInfo? Snapshot(Session s)
    {
        try
        {
            var pb = s.GetPlaybackInfo();
            var tl = s.GetTimelineProperties();
            var c = pb.Controls;
            var dur = tl.EndTime - tl.StartTime;
            var pos = tl.Position - tl.StartTime;
            // the timeline is sampled at LastUpdatedTime; bring it to now if playing
            long ts = Stopwatch.GetTimestamp();
            bool playing = pb.PlaybackStatus == PlaybackStatus.Playing;
            if (playing && tl.LastUpdatedTime.Year > 2000)
            {
                var since = DateTimeOffset.Now - tl.LastUpdatedTime;
                if (since > TimeSpan.Zero && since < TimeSpan.FromHours(6)) pos += since * (pb.PlaybackRate ?? 1);
            }
            if (pos < TimeSpan.Zero) pos = TimeSpan.Zero;
            if (dur > TimeSpan.Zero && pos > dur) pos = dur;
            int count = SessionCount();
            return new MediaInfo(s.SourceAppUserModelId, AppName(s.SourceAppUserModelId), _title, _artist, playing,
                pos, dur < TimeSpan.Zero ? TimeSpan.Zero : dur, ts, pb.PlaybackRate ?? 1,
                c.IsPreviousEnabled, c.IsNextEnabled, c.IsPlayPauseToggleEnabled || c.IsPlayEnabled || c.IsPauseEnabled,
                c.IsPlaybackPositionEnabled && dur > TimeSpan.Zero, _art, count, _meter?.DeviceName ?? "");
        }
        catch (Exception ex) { Log.Debug(ex, "Media snapshot failed"); return null; }
    }

    void Publish() { if (_current is { } s) _ = RefreshAsync(propsToo: false); }

    void Set(MediaInfo? m)
    {
        if (_disposed) return;
        bool same = m is not null && _last is not null && m with { PositionTs = 0, Position = default } == _last with { PositionTs = 0, Position = default }
            && Math.Abs((m.Position - _last.PositionNow()).TotalSeconds) < 1.5;
        if (m is null && _last is null) return;
        _last = m;
        if (same) return;
        _changed(m);
    }

    /// <summary>Friendly app name from the AUMID ("Spotify.exe", "MSEdge", "Microsoft.ZuneMusic_8wekyb3d8bbwe!Microsoft.ZuneMusic").</summary>
    static string AppName(string aumid)
    {
        string a = aumid;
        int bang = a.LastIndexOf('!'); if (bang >= 0) a = a[(bang + 1)..];
        if (a.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) a = a[..^4];
        a = a.Split('.', '_').LastOrDefault(x => x.Length > 0) ?? a;
        return a.ToLowerInvariant() switch
        {
            "spotify" => "Spotify",
            "msedge" => "Edge",
            "chrome" => "Chrome",
            "brave" => "Brave",
            "firefox" => "Firefox",
            "vlc" => "VLC",
            "zunemusic" or "mediaplayer" => "Media Player",
            _ => a.Length > 0 ? char.ToUpperInvariant(a[0]) + a[1..] : "Media",
        };
    }

    // ------------------------------------------------------------------ artwork
    /// <summary>Decode an image to a square BGRA bitmap (centre-cropped) with its palette. Also used for app icons.</summary>
    internal static async Task<Artwork?> DecodeAsync(IRandomAccessStreamReference thumb, uint size = ArtSize)
    {
        try
        {
            using var stream = await thumb.OpenReadAsync();
            var dec = await BitmapDecoder.CreateAsync(stream);
            uint w = dec.PixelWidth, h = dec.PixelHeight;
            if (w == 0 || h == 0) return null;
            // scale the short side to size, then crop the centre square (video thumbnails are 16:9)
            double k = (double)size / Math.Min(w, h);
            uint sw = (uint)Math.Max(size, Math.Round(w * k)), sh = (uint)Math.Max(size, Math.Round(h * k));
            var t = new BitmapTransform
            {
                ScaledWidth = sw, ScaledHeight = sh, InterpolationMode = BitmapInterpolationMode.Fant,
                Bounds = new BitmapBounds { X = (sw - size) / 2, Y = (sh - size) / 2, Width = size, Height = size },
            };
            var px = await dec.GetPixelDataAsync(BitmapPixelFormat.Bgra8, BitmapAlphaMode.Premultiplied, t,
                ExifOrientationMode.RespectExifOrientation, ColorManagementMode.ColorManageToSRgb);
            var bytes = px.DetachPixelData();
            if (bytes.Length < size * size * 4) return null;
            ulong fnv = 14695981039346656037;   // FNV-1a over a sample of the pixels: same image → same hash
            for (int i = 0; i < bytes.Length; i += 7) { fnv ^= bytes[i]; fnv *= 1099511628211; }
            return new Artwork(0, (int)size, bytes, Palette(bytes)) { Hash = fnv };
        }
        catch (Exception ex) { Log.Debug(ex, "Artwork decode failed"); return null; }
    }

    /// <summary>
    /// Three colours for the waveform and the liquid background: the most common vivid hues in the art
    /// (12 hue buckets weighted by saturation × brightness), falling back to the average colour.
    /// </summary>
    static uint[] Palette(byte[] bgra)
    {
        var sum = new double[12, 4];   // r, g, b, weight
        double ar = 0, ag = 0, ab = 0; int n = 0;
        for (int i = 0; i < bgra.Length; i += 16)   // every 4th pixel is plenty
        {
            double b = bgra[i] / 255.0, g = bgra[i + 1] / 255.0, r = bgra[i + 2] / 255.0;
            ar += r; ag += g; ab += b; n++;
            double max = Math.Max(r, Math.Max(g, b)), min = Math.Min(r, Math.Min(g, b)), d = max - min;
            if (max < 0.12 || d < 0.08) continue;
            double hue = d == 0 ? 0 : max == r ? ((g - b) / d + 6) % 6 : max == g ? (b - r) / d + 2 : (r - g) / d + 4;
            int bucket = (int)(hue * 2) % 12;
            double wgt = (d / max) * max;
            sum[bucket, 0] += r * wgt; sum[bucket, 1] += g * wgt; sum[bucket, 2] += b * wgt; sum[bucket, 3] += wgt;
        }
        var picks = Enumerable.Range(0, 12).Where(k => sum[k, 3] > 0.5).OrderByDescending(k => sum[k, 3]).Take(3)
            .Select(k => Pack(sum[k, 0] / sum[k, 3], sum[k, 1] / sum[k, 3], sum[k, 2] / sum[k, 3])).ToList();
        uint avg = n > 0 ? Pack(ar / n, ag / n, ab / n) : Pack(0.6, 0.6, 0.65);
        while (picks.Count < 3) picks.Add(picks.Count == 0 ? avg : picks[^1]);
        return [.. picks];
    }

    static uint Pack(double r, double g, double b)
    {
        // lift dark colours so they read on black, keep their hue
        double max = Math.Max(r, Math.Max(g, b));
        if (max < 0.55 && max > 0) { double k = 0.55 / max; r *= k; g *= k; b *= k; }
        return 0xFF000000 | ((uint)(Math.Clamp(r, 0, 1) * 255) << 16) | ((uint)(Math.Clamp(g, 0, 1) * 255) << 8) | (uint)(Math.Clamp(b, 0, 1) * 255);
    }

    // ------------------------------------------------------------------ commands (from the island)
    Session? Current { get { lock (_gate) return _current; } }

    public async void TogglePlayPause()
    {
        if (_onVlc) { _vlc?.PlayPause(); return; }
        try { if (Current is { } s) await s.TryTogglePlayPauseAsync(); } catch (Exception ex) { Log.Warning(ex, "Play/pause failed"); }
    }

    public async void Next()
    {
        if (_onVlc) { _vlc?.Next(); return; }
        try { if (Current is { } s) await s.TrySkipNextAsync(); } catch (Exception ex) { Log.Warning(ex, "Next failed"); }
    }

    public async void Previous()
    {
        if (_onVlc) { _vlc?.Previous(); return; }
        try { if (Current is { } s) await s.TrySkipPreviousAsync(); } catch (Exception ex) { Log.Warning(ex, "Previous failed"); }
    }

    public async void Seek(TimeSpan position)
    {
        try
        {
            if (Current is not { } s) return;
            var tl = s.GetTimelineProperties();
            await s.TryChangePlaybackPositionAsync((tl.StartTime + position).Ticks);
        }
        catch (Exception ex) { Log.Warning(ex, "Seek failed"); }
    }

    /// <summary>Follow the next media session (the island's app chip).</summary>
    public void NextSession()
    {
        if (_mgr is null) return;
        lock (_gate)
        {
            // VLC (when open) is the last entry, represented by null
            var list = _hooked.Keys.Cast<Session?>().ToList();
            if (_vlc?.Available == true) list.Add(null);
            if (list.Count < 2) return;
            int i = _onVlc ? list.Count - 1 : _current is null ? -1 : list.IndexOf(_current);
            var next = list[(i + 1) % list.Count];
            if (next is null) { _onVlc = true; _pinnedId = VlcId; }
            else { _onVlc = false; _current = next; _pinnedId = next.SourceAppUserModelId; }
            _itemKey = "";
        }
        _ = RefreshAsync();
    }

    public void Dispose()
    {
        _disposed = true;
        lock (_gate)
        {
            foreach (var s in _hooked.Keys) Unhook(s);
            _hooked.Clear();
        }
        _vlc?.Dispose();
        _sessions?.Dispose();
        _meter?.Dispose();
    }
}
