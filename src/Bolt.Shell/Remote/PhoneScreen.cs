using System.Buffers.Binary;
using System.Drawing.Imaging;
using System.IO;
using System.Runtime.InteropServices;
using System.Text.Json;
using Serilog;

namespace Bolt.Shell.Remote;

/// <summary>A picture of the screen: four bytes for each point (blue, green, red, unused), row by row.</summary>
public sealed record Picture(int W, int H, byte[] Px);

/// <summary>This PC's screen, mouse and keyboard, for a phone that may use them. Places go from 0 to 1 across the screen.</summary>
public interface IPcScreen : IDisposable
{
    /// <summary>The screen as it is now, not wider than this; null when Windows shows nothing (locked, or asking for an administrator).</summary>
    Picture? Look(int width);
    (double X, double Y) Cursor();
    void Move(double x, double y);
    void Button(bool right, bool down);
    void Wheel(double notches);
    /// <summary>"enter", "ctrl+c", …</summary>
    void Key(string keys);
    void Type(string text);
}

/// <summary>
/// The live screen on a phone, and the phone's touchpad and keyboard. Only the parts that changed are sent, as JPEG, locked like every other
/// message. A far phone gets a few pictures ahead, or each would wait for the way there and back; when they start to queue up on a slow line, fewer:
/// a slow line means fewer pictures and not older ones.
/// </summary>
public sealed class PhoneScreen : IDisposable
{
    const int Tile = 64, Normal = 1280, Sharp = 1920, PartW = 960, PartH = 320;
    /// <summary>Without a touch for this long it ends by itself. Tests make it shorter.</summary>
    public static TimeSpan Idle { get; set; } = TimeSpan.FromMinutes(5);
    static readonly ImageCodecInfo Jpeg = ImageCodecInfo.GetImageEncoders().First(c => c.MimeType == "image/jpeg");

    readonly IPcScreen _pc;
    readonly Action<object> _send;
    readonly Action<byte[]> _picture;
    readonly Action<string> _over;
    readonly AutoResetEvent _wake = new(false);
    readonly Dictionary<ushort, long> _sentAt = [];
    readonly bool[] _down = new bool[2];
    readonly object _hands = new();
    volatile bool _stop, _sharp;
    ushort _sent, _got;
    long _hand = Environment.TickCount64, _heard = Environment.TickCount64;
    double _took = 200, _best = 200;      // how long a picture needs to the phone and back, in ms: lately, and when nothing is in the way
    double _ahead = 2;                    // so many pictures may be on their way
    const int MostAhead = 6;

    public PhoneScreen(IPcScreen pc, Action<object> send, Action<byte[]> picture, Action<string> over)
    {
        (_pc, _send, _picture, _over) = (pc, send, picture, over);
        new Thread(Run) { IsBackground = true, Name = "Phone screen" }.Start();
    }

    volatile int _way;      // counts the changes between the direct connection and the relay
    /// <summary>The pictures go another way from now on: a whole one first. Its number lets the phone drop older ones that come in late.</summary>
    public void OtherWay() { Interlocked.Increment(ref _way); _wake.Set(); }
    /// <summary>Asked when nothing came back for a while. True: they go another way now.</summary>
    public Func<bool>? Stuck { get; set; }
    int _pictures; long _bytes;
    public string Summary { get { lock (_sentAt) return $"{_pictures} pictures, {_bytes / 1024} KB, {_took:0} ms there and back"; } }

    /// <summary>The phone has drawn this picture.</summary>
    public void Got(int n)
    {
        lock (_sentAt)
        {
            if (!_sentAt.Remove((ushort)n, out long at)) return;
            _got = (ushort)n; _heard = Environment.TickCount64;
            double took = _heard - at;
            _took = _took * 0.7 + took * 0.3;
            // with only two on their way, waiting is hardly ever a queue: then the way itself has become longer (from Wi-Fi to mobile data)
            _best = Math.Min(took, _best + (_ahead <= 2 ? Math.Max(3, (took - _best) * 0.2) : 3));
            _ahead = took < _best * 1.25 + 60 ? Math.Min(MostAhead, _ahead + 1 / _ahead) : Math.Max(2, _ahead * 0.8);
        }
        _wake.Set();
    }

    /// <summary>Zoomed in on the phone: a sharper picture.</summary>
    public void View(bool sharp) { _sharp = sharp; _wake.Set(); }

    /// <summary>What the finger did: ["m",x,y] move, ["c",b] click, ["d",b] and ["u",b] press and let go, ["w",n] wheel, ["k",keys], ["t",text].</summary>
    public void Hand(JsonElement events)
    {
        if (events.ValueKind != JsonValueKind.Array) return;
        _hand = Environment.TickCount64;
        lock (_hands)
        {
            int n = 0;
            foreach (var e in events.EnumerateArray())
            {
                if (_stop || ++n > 60 || e.ValueKind != JsonValueKind.Array || e.GetArrayLength() < 2) return;
                switch (e[0].GetString())
                {
                    case "m" when e.GetArrayLength() == 3: _pc.Move(Part(e[1]), Part(e[2])); break;
                    case "c": Press(e[1], true); Press(e[1], false); break;
                    case "d": Press(e[1], true); break;
                    case "u": Press(e[1], false); break;
                    case "w": _pc.Wheel(Math.Clamp(Number(e[1]), -20, 20)); break;
                    case "k" when e[1].GetString() is { Length: > 0 and < 30 } keys: _pc.Key(keys); break;
                    case "t" when e[1].GetString() is { Length: > 0 } text: _pc.Type(text.Length > 500 ? text[..500] : text); break;
                }
            }
        }
        _wake.Set();
    }

    static double Number(JsonElement e) => e.GetDouble() is var d && double.IsFinite(d) ? d : 0;
    static double Part(JsonElement e) => Math.Clamp(Number(e), 0, 1);

    void Press(JsonElement which, bool down)
    {
        int b = Number(which) > 0 ? 1 : 0;
        if (!down && !_down[b]) return;
        _down[b] = down;
        _pc.Button(b == 1, down);
    }

    void Run()
    {
        Picture? before = null;
        (double X, double Y) cursor = (-1, -1);
        bool dark = false, rough = false;
        long changed = 0;
        int way = 0; int pause = 60;      // a slow PC rests longer between two looks, so this never takes more than about half of one core
        try
        {
            while (!_stop)
            {
                long now = Environment.TickCount64;
                _wake.WaitOne(dark ? 500 : now - changed < 1500 || now - _hand < 1500 ? pause : 200);      // nothing moves: look less often
                if (_stop) return;
                now = Environment.TickCount64;
                if (now - _hand > Idle.TotalMilliseconds) { _over("idle"); return; }
                if (way != _way)
                {
                    way = _way; before = null; cursor = (-1, -1);
                    lock (_sentAt) { _sentAt.Clear(); _took = _best = 150; _ahead = 2; _heard = now; }
                }
                int ahead;
                lock (_sentAt) ahead = _sentAt.Count;
                if (ahead > 0 && now - _heard > 20000 && now - Oldest() > 20000) { _over("gone"); return; }

                if (ahead > 0 && now - _heard > 3000 && now - Oldest() > 3000 && Stuck?.Invoke() == true) continue;

                var at = _pc.Cursor();
                if (Math.Abs(at.X - cursor.X) + Math.Abs(at.Y - cursor.Y) > 0.0004) { cursor = at; _send(new { t = "cur", x = Math.Round(at.X, 4), y = Math.Round(at.Y, 4) }); }
                if (ahead >= (int)_ahead) continue;

                long began = System.Diagnostics.Stopwatch.GetTimestamp();
                var picture = _pc.Look(_sharp ? Sharp : Normal);
                pause = (int)Math.Clamp(System.Diagnostics.Stopwatch.GetElapsedTime(began).TotalMilliseconds * 1.2, 25, 150);
                if (picture is null)
                {
                    if (!dark) _send(new { t = "dark" });
                    dark = true; before = null;
                    continue;
                }
                dark = false;
                double queue = _took - _best;
                int quality = queue > 900 ? 35 : queue > 350 ? 50 : 70;
                var parts = Changed(before, picture);
                if (parts.Count > 0) { changed = now; rough = quality < 70; }
                else if (rough && now - changed > 1000) { parts = Changed(null, picture); quality = 75; rough = false; }      // it's quiet now: once more, properly
                else continue;
                before = picture;
                Send(picture, parts, quality, way);
            }
        }
        catch (Exception ex) { Log.Error(ex, "Phone: the live screen stopped"); if (!_stop) _over("error"); }
        finally { LetGo(); _pc.Dispose(); }
    }

    long Oldest() { lock (_sentAt) return _sentAt.Count == 0 ? long.MaxValue : _sentAt.Values.Min(); }

    /// <summary>The areas that differ, in whole tiles; neighbours are put together.</summary>
    public static List<(int X, int Y, int W, int H)> Changed(Picture? a, Picture b)
    {
        if (a is null || a.W != b.W || a.H != b.H) return Split([(0, 0, b.W, b.H)]);
        var found = new List<(int X, int Y, int W, int H)>();
        for (int y = 0; y < b.H; y += Tile)
        {
            int h = Math.Min(Tile, b.H - y), from = -1;
            for (int x = 0; ; x += Tile)
            {
                bool end = x >= b.W, differs = !end && Differs(a, b, x, y, Math.Min(Tile, b.W - x), h);
                if (differs) { if (from < 0) from = x; continue; }
                if (from >= 0)
                {
                    int w = Math.Min(x, b.W) - from, above = found.FindIndex(r => r.X == from && r.W == w && r.Y + r.H == y);
                    if (above >= 0) found[above] = found[above] with { H = found[above].H + h }; else found.Add((from, y, w, h));
                    from = -1;
                }
                if (end) break;
            }
        }
        if (found.Count > 16)
        {
            int x = found.Min(r => r.X), y = found.Min(r => r.Y);
            found = [(x, y, found.Max(r => r.X + r.W) - x, found.Max(r => r.Y + r.H) - y)];
        }
        return Split(found);
    }

    static bool Differs(Picture a, Picture b, int x, int y, int w, int h)
    {
        for (int r = y; r < y + h; r++)
        {
            int at = (r * b.W + x) * 4;
            if (!a.Px.AsSpan(at, w * 4).SequenceEqual(b.Px.AsSpan(at, w * 4))) return true;
        }
        return false;
    }

    /// <summary>Big areas go in pieces, so that no message is longer than the relay takes.</summary>
    static List<(int X, int Y, int W, int H)> Split(List<(int X, int Y, int W, int H)> all)
    {
        var parts = new List<(int, int, int, int)>();
        foreach (var r in all)
            for (int y = r.Y; y < r.Y + r.H; y += PartH)
                for (int x = r.X; x < r.X + r.W; x += PartW)
                    parts.Add((x, y, Math.Min(PartW, r.X + r.W - x), Math.Min(PartH, r.Y + r.H - y)));
        return parts;
    }

    /// <summary>Each piece: 1, whether it's the last (and above that bit, which way it goes: OtherWay), the picture's number, its whole size, where the piece goes (two bytes each), then the JPEG.</summary>
    void Send(Picture p, List<(int X, int Y, int W, int H)> parts, int quality, int way)
    {
        ushort n = ++_sent;
        lock (_sentAt) { _sentAt[n] = Environment.TickCount64; _pictures++; }
        var pin = GCHandle.Alloc(p.Px, GCHandleType.Pinned);
        try
        {
            for (int i = 0; i < parts.Count; i++)
            {
                var r = parts[i];
                using var part = new System.Drawing.Bitmap(r.W, r.H, p.W * 4, PixelFormat.Format32bppRgb, pin.AddrOfPinnedObject() + (r.Y * p.W + r.X) * 4);
                using var to = new MemoryStream();
                to.Write(stackalloc byte[12]);
                using (var how = new EncoderParameters(1)) { how.Param[0] = new EncoderParameter(Encoder.Quality, (long)quality); part.Save(to, Jpeg, how); }
                byte[] all = to.ToArray();
                all[0] = 1; all[1] = (byte)((i == parts.Count - 1 ? 1 : 0) | way << 1);
                int at = 2;
                foreach (int v in (ReadOnlySpan<int>)[n, p.W, p.H, r.X, r.Y]) { BinaryPrimitives.WriteUInt16BigEndian(all.AsSpan(at), (ushort)v); at += 2; }
                lock (_sentAt) _bytes += all.Length;
                _picture(all);
            }
        }
        finally { pin.Free(); }
    }

    /// <summary>A mouse button never stays down after the phone is gone.</summary>
    void LetGo() { lock (_hands) for (int b = 0; b < 2; b++) if (_down[b]) { _down[b] = false; _pc.Button(b == 1, false); } }

    public void Dispose() { _stop = true; _wake.Set(); }
}
