using System.Numerics;
using Bolt.Shell.Core;
using Vortice.Direct2D1;
using Vortice.DirectWrite;
using Vortice.Mathematics;

namespace Bolt.Shell.Island;

internal readonly record struct Box(float X, float Y, float W, float H)
{
    public Vector2 Center => new(X + W / 2, Y + H / 2);
    public static Box Lerp(Box a, Box b, float t) =>
        new(a.X + (b.X - a.X) * t, a.Y + (b.Y - a.Y) * t, a.W + (b.W - a.W) * t, a.H + (b.H - a.H) * t);
}

/// <summary>Art, Wave, Progress and Liquid are media elements; the last three are drawn live from the clock while playing.</summary>
internal enum ElemKind { Text, Dot, Ring, ChipBg, Bar, Icon, Art, Wave, Progress, Liquid, Volume, Arc, Orb, VoiceBars, Mark }
internal enum TextStyle { Time, Title, Body, Chip, Big, Small }
internal enum Tone { White, Grey, Amber, AmberFill, Green, Placeholder, Red, Blue, Track, Dim, Soft, GreenFill, Black }

/// <summary>Where the output picker's parts sit. Shared by layout (drawing) and the window (clicks).</summary>
internal readonly record struct OutputRects(Box Back, Box Title, Box More, Box[] Rows)
{
    public static OutputRects For(float x, float y, float w, float h, int rows)
    {
        const float pad = (float)IslandSpec.Padding;
        float ix = x + pad + 6, right = x + w - pad - 6;
        var back = new Box(ix - 2, y + pad + 1, 22, 22);
        var title = new Box(ix + 26, y + pad + 1, 160, 22);
        var more = new Box(right - 90, y + pad + 1, 90, 22);
        var list = new Box[rows];
        for (int i = 0; i < rows; i++) list[i] = new Box(ix - 8, y + pad + 32 + i * 30, right - ix + 16, 28);
        return new OutputRects(back, title, more, list);
    }
}

/// <summary>AI cards: orb on the left, text beside it, voice bars on the right; Allow / Cancel on the confirm card.</summary>
internal readonly record struct AiRects(Box Orb, Box Text, Box Bars, Box Allow, Box Cancel)
{
    public static AiRects For(float x, float y, float w, float h)
    {
        const float pad = (float)IslandSpec.Padding;
        float ix = x + pad + 6, right = x + w - pad - 6;
        bool tall = h > 100;
        var orb = new Box(ix, tall ? y + pad + 4 : y + (h - 44) / 2, 44, 44);
        var text = new Box(ix + 58, tall ? y + pad + 4 : y + h / 2 - 22, 0, 44);
        var bars = new Box(right - 44, y + (h - 22) / 2, 40, 22);
        var cancel = new Box(right - 96, y + h - pad - 36, 96, 34);
        var allow = new Box(cancel.X - 10 - 96, cancel.Y, 96, 34);
        return new AiRects(orb, text, bars, allow, cancel);
    }
}

/// <summary>Where the utility screens' controls sit. Shared by layout (drawing) and the window (clicks).</summary>
internal readonly record struct UtilRects(Box Ring, Box Time, Box Label, Box Chip, Box Main, Box Side, Box[] Presets, Box Start)
{
    public static readonly int[] PresetMinutes = [1, 5, 10, 25, 60];

    public static UtilRects For(float x, float y, float w, float h)
    {
        const float pad = (float)IslandSpec.Padding;
        float ix = x + pad + 6, right = x + w - pad - 6;
        var ring = new Box(ix, y + pad + 2, 56, 56);
        var time = new Box(ix + 70, y + pad, 200, 42);
        var label = new Box(ix + 72, y + pad + 40, 200, 18);
        var chip = new Box(ix, y + h - pad - 30, 84, 30);
        var main = new Box(right - 92, y + h - pad - 40, 40, 40);
        var side = new Box(right - 40, y + h - pad - 40, 40, 40);
        var presets = new Box[PresetMinutes.Length];
        for (int i = 0; i < presets.Length; i++) presets[i] = new Box(ix + i * 62, y + pad + 56, 56, 28);
        var start = new Box(right - 86, y + pad + 4, 86, 34);
        return new UtilRects(ring, time, label, chip, main, side, presets, start);
    }

    /// <summary>File / calendar card: thumbnail on the left, text beside it, a "Show" chip on the right.</summary>
    public static (Box Thumb, Box Text, Box Chip) FileCard(float x, float y, float w, float h)
    {
        const float pad = (float)IslandSpec.Padding;
        float ix = x + pad + 6, right = x + w - pad - 6;
        var thumb = new Box(ix, y + (h - 52) / 2, 52, 52);
        var text = new Box(ix + 64, y + h / 2 - 22, 0, 44);
        var chip = new Box(right - 70, y + (h - 30) / 2, 70, 30);
        return (thumb, text, chip);
    }

    /// <summary>Launcher slots (icon + name), centred in a row under the header.</summary>
    public static Box[] AppSlots(float x, float y, float w, float h, int n)
    {
        const float pad = (float)IslandSpec.Padding, sw = 52, gap = 8;
        float total = n * sw + (n - 1) * gap, x0 = x + (w - total) / 2;
        var r = new Box[n];
        for (int i = 0; i < n; i++) r[i] = new Box(x0 + i * (sw + gap), y + pad + 36, sw, 60);
        return r;
    }
}

/// <summary>Where the expanded media player's parts sit. Shared by layout (drawing) and the window (clicks).</summary>
internal readonly record struct MediaRects(Box Art, Box Wave, Box Row, Box Bar, Box Prev, Box Play, Box Next, Box List, Box Output,
    Box Vol, Box VolBar, float TextX, float TextRight)
{
    public const float TimeW = 40;

    /// <summary>
    /// 160 pt tall: artwork + title (14–62), progress row (70–84), controls (centre 106), volume row (centre 138).
    /// </summary>
    public static MediaRects For(float x, float y, float w, float h)
    {
        const float pad = (float)IslandSpec.Padding;
        float ix = x + pad + 6, right = x + w - pad - 6;
        var art = new Box(ix, y + pad, 48, 48);
        var wave = new Box(right - 30, art.Y + 6, 28, 18);
        // progress row: elapsed · bar · remaining
        var row = new Box(ix, art.Y + art.H + 8, right - ix, 14);
        var bar = new Box(ix + TimeW + 6, row.Y + 4.5f, row.W - 2 * (TimeW + 6), 5);
        float cy = row.Y + row.H + 22, cx = x + w / 2;
        var play = new Box(cx - 16, cy - 16, 32, 32);
        var prev = new Box(cx - 62 - 14, cy - 14, 28, 28);
        var next = new Box(cx + 62 - 14, cy - 14, 28, 28);
        var list = new Box(ix, cy - 11, 22, 22);
        var output = new Box(right - 24, cy - 12, 24, 24);
        // volume row: 🔈 ━━━━── 🔊
        float vy = y + h - pad - 8;
        var vol = new Box(ix, vy - 8, right - ix, 16);
        var volBar = new Box(ix + 24, vy - 2.5f, vol.W - 48, 5);
        return new MediaRects(art, wave, row, bar, prev, play, next, list, output, vol, volBar, art.X + art.W + 12, wave.X - 10);
    }
}

/// <summary>How an element arrives. Compact items emerge outward from the camera area, like Apple's compact Live Activities.</summary>
internal enum Enter { Rise, OutLeft, OutRight, Bounce }

/// <summary>
/// One animatable piece of island content. Elements with the same Key in consecutive states are treated as the
/// same thing: they glide to their new place instead of fading out and in (Apple: "animate existing elements to
/// their new positions"). Text boxes are tight to the measured text.
/// </summary>
internal sealed record Elem(string Key, ElemKind Kind, Box Box, int Order, Enter Enter = Enter.Rise,
    string Text = "", TextStyle Style = TextStyle.Body, Tone Tone = Tone.White,
    IconId Icon = IconId.None, float Value = 0, bool Flag = false)
{
    /// <summary>Icon accent (battery fill, drive light, shield…); defaults to Tone.</summary>
    public Tone? AccentTone { get; init; }
    /// <summary>Text that changes faster than the digit roll can finish (a running stopwatch): swap it in place.</summary>
    public bool NoRoll { get; init; }
    /// <summary>Media payload: Artwork for Art; MediaInfo for Wave, Progress and Liquid.</summary>
    public object? Data { get; init; }
}

/// <summary>Lays out and draws island content. Units are DIPs, laid out at the state's final size.</summary>
internal sealed class ContentPainter : IDisposable
{
    readonly IDWriteFactory _dw;
    readonly Dictionary<TextStyle, IDWriteTextFormat> _fmt = new();
    readonly Dictionary<Tone, ID2D1SolidColorBrush> _brush = new();
    readonly Dictionary<(TextStyle, string), float> _widths = new();
    readonly Icons _icons;
    readonly ID2D1DeviceContext _ctx;
    readonly ID2D1SolidColorBrush _dyn;   // recoloured per draw (waveform bars, liquid base)

    public ContentPainter(ID2D1DeviceContext ctx, IDWriteFactory dw)
    {
        _dw = dw;
        _icons = new Icons(ctx);
        const string family = "Segoe UI Variable Display";
        _fmt[TextStyle.Time] = dw.CreateTextFormat(family, null, FontWeight.SemiBold, FontStyle.Normal, FontStretch.Normal, 32f, "");
        _fmt[TextStyle.Title] = dw.CreateTextFormat(family, null, FontWeight.SemiBold, FontStyle.Normal, FontStretch.Normal, 15f, "");
        _fmt[TextStyle.Body] = dw.CreateTextFormat(family, null, FontWeight.Normal, FontStyle.Normal, FontStretch.Normal, 13f, "");
        _fmt[TextStyle.Chip] = dw.CreateTextFormat(family, null, FontWeight.Bold, FontStyle.Normal, FontStretch.Normal, 9.5f, "");
        _fmt[TextStyle.Big] = dw.CreateTextFormat(family, null, FontWeight.SemiBold, FontStyle.Normal, FontStretch.Normal, 22f, "");
        _fmt[TextStyle.Small] = dw.CreateTextFormat(family, null, FontWeight.SemiBold, FontStyle.Normal, FontStretch.Normal, 11f, "");
        foreach (var f in _fmt.Values)
        {
            f.WordWrapping = WordWrapping.NoWrap;
            f.ParagraphAlignment = ParagraphAlignment.Center;
            f.TextAlignment = TextAlignment.Leading;
        }
        var amber = new Color4(1f, 0.624f, 0.039f, 1);                   // #FF9F0A
        _brush[Tone.White] = ctx.CreateSolidColorBrush(new Color4(0.96f, 0.96f, 0.97f, 1));
        _brush[Tone.Grey] = ctx.CreateSolidColorBrush(new Color4(0.60f, 0.60f, 0.63f, 1));
        _brush[Tone.Amber] = ctx.CreateSolidColorBrush(amber);
        _brush[Tone.AmberFill] = ctx.CreateSolidColorBrush(new Color4(amber.R, amber.G, amber.B, 0.18f));
        _brush[Tone.Green] = ctx.CreateSolidColorBrush(new Color4(0.204f, 0.78f, 0.349f, 1));   // #34C759
        _brush[Tone.GreenFill] = ctx.CreateSolidColorBrush(new Color4(0.204f, 0.78f, 0.349f, 0.2f));
        _brush[Tone.Placeholder] = ctx.CreateSolidColorBrush(new Color4(0.11f, 0.11f, 0.118f, 1));
        _brush[Tone.Black] = ctx.CreateSolidColorBrush(new Color4(0, 0, 0, 1));
        _brush[Tone.Red] = ctx.CreateSolidColorBrush(new Color4(1f, 0.271f, 0.227f, 1));                 // #FF453A
        _brush[Tone.Blue] = ctx.CreateSolidColorBrush(new Color4(0.039f, 0.518f, 1f, 1));                 // #0A84FF
        _brush[Tone.Track] = ctx.CreateSolidColorBrush(new Color4(1, 1, 1, 0.16f));
        _brush[Tone.Dim] = ctx.CreateSolidColorBrush(new Color4(1, 1, 1, 0.32f));
        _brush[Tone.Soft] = ctx.CreateSolidColorBrush(new Color4(1, 1, 1, 0.72f));
        _ctx = ctx;
        _dyn = ctx.CreateSolidColorBrush(new Color4(1, 1, 1, 1));
    }

    public float Measure(TextStyle style, string text)
    {
        if (text.Length == 0) return 0;
        if (_widths.TryGetValue((style, text), out float w)) return w;
        using var layout = _dw.CreateTextLayout(text, _fmt[style], 4096, 100);
        w = layout.Metrics.WidthIncludingTrailingWhitespace;
        if (_widths.Count > 512) _widths.Clear();
        _widths[(style, text)] = w;
        return w;
    }

    Elem Text(string key, string text, TextStyle style, Tone tone, float x, float y, float w, float h,
        TextAlignment align, int order, Enter enter = Enter.Rise)
    {
        float tw = Measure(style, text);
        float tx = align switch { TextAlignment.Trailing => x + w - tw, TextAlignment.Center => x + (w - tw) / 2, _ => x };
        return new Elem(key, ElemKind.Text, new Box(tx, y, tw, h), order, enter, text, style, tone);
    }

    /// <summary>Elements for a state laid out in the box (x, y, w, h). ring = where the second-activity bubble's icon ends up.</summary>
    public List<Elem> Layout(IslandContent c, float x, float y, float w, float h, Box ring)
    {
        const float pad = (float)IslandSpec.Padding;
        var list = new List<Elem>();
        switch (c.Id)
        {
            case IslandStateId.Clock:
            {
                const float th = 84;
                list.Add(Text("time", c.Line1, TextStyle.Time, Tone.White, x + pad + 6, y, w / 2, th, TextAlignment.Leading, 0));
                list.Add(Text("weekday", c.Line2, TextStyle.Body, Tone.Grey, x + w / 2, y + th / 2 - 22, w / 2 - pad - 6, 20, TextAlignment.Trailing, 1));
                list.Add(Text("date", c.Line3, TextStyle.Title, Tone.White, x + w / 2, y + th / 2 - 2, w / 2 - pad - 6, 22, TextAlignment.Trailing, 2));
                break;
            }
            case IslandStateId.TimerSetup:
            case IslandStateId.TimerExpanded:
            case IslandStateId.TimerDone:
            case IslandStateId.StopwatchExpanded:
                LayoutUtil(c, x, y, w, h, list);
                break;
            case IslandStateId.ClipHistory:
            case IslandStateId.Notes:
            case IslandStateId.Watching:
                LayoutList(c, x, y, w, h, list);
                break;
            case IslandStateId.SysMonitor:
                LayoutMonitor(c, x, y, w, h, list);
                break;
            case IslandStateId.Launcher:
            case IslandStateId.Shelf:
                LayoutLauncher(c, x, y, w, h, list);
                break;
            case IslandStateId.FileSaved:
            case IslandStateId.CalendarAlert:
            case IslandStateId.DropZone:
                LayoutFileCard(c, x, y, w, h, list);
                break;
            case >= IslandStateId.AiWake and <= IslandStateId.AiCancelled:
                LayoutAi(c, x, y, w, h, list);
                break;
            case IslandStateId.TimerCompact:
            case IslandStateId.StopwatchCompact:
                LayoutUtilCompact(c, x, y, w, h, list, ring);
                break;

            case IslandStateId.PreviewCompact:
            case IslandStateId.PreviewSplit:
            {
                float lead = (float)IslandSpec.CompactLead;
                // leading zone: status dot; trailing zone: PREVIEW tag. The centre (camera area) stays empty.
                float cx = x + lead / 2 + 2, cy = y + h / 2;
                list.Add(new Elem("dot", ElemKind.Dot, new Box(cx - 6.5f, cy - 6.5f, 13, 13), 0, Enter.Bounce, Tone: Tone.Green));
                list.Add(Text("tag", "PREVIEW", TextStyle.Chip, Tone.Amber, x + w - lead, y, lead - 4, h, TextAlignment.Center, 1, Enter.OutRight));
                if (c.Split) list.Add(new Elem("bubble.ring", ElemKind.Ring, ring, 2, Enter.Bounce, Tone: Tone.Amber));
                break;
            }

            case IslandStateId.PreviewExpanded84:
            case IslandStateId.PreviewExpanded124:
            case IslandStateId.PreviewExpanded160:
            {
                float ix = x + pad + 6, iy = y + pad;
                list.Add(new Elem("chip", ElemKind.ChipBg, new Box(ix, iy, 58, 17), 0, Tone: Tone.AmberFill));
                list.Add(Text("tag", "PREVIEW", TextStyle.Chip, Tone.Amber, ix, iy, 58, 17, TextAlignment.Center, 0));
                list.Add(Text("title", c.Line1, TextStyle.Title, Tone.White, ix + 68, iy - 2, w - 2 * pad - 80, 21, TextAlignment.Leading, 1));
                list.Add(Text("subtitle", c.Line2, TextStyle.Body, Tone.Grey, ix, iy + 24, w - 2 * pad - 12, 20, TextAlignment.Leading, 2));
                // placeholder rows show the usable content area at this height
                float rowY = iy + 52, bottom = y + h - pad;
                for (int i = 0; rowY + 14 <= bottom; i++, rowY += 22)
                    list.Add(new Elem($"row{i}", ElemKind.Bar, new Box(ix, rowY, w - 2 * pad - 12, 14), 3 + i, Tone: Tone.Placeholder));
                break;
            }
            case IslandStateId.PhoneControl:
            {
                var r = UtilRects.FileCard(x, y, w, h);
                float tx = x + pad + 32, tw = r.Chip.X - 10 - tx;
                list.Add(new Elem("live", ElemKind.Dot, new Box(x + pad + 8, y + h / 2 - 6, 12, 12), 0, Enter.Bounce, Tone: Tone.Red));
                list.Add(Text("title", Fit(TextStyle.Title, c.Line1, tw), TextStyle.Title, Tone.White, tx, r.Text.Y, tw, 22, TextAlignment.Leading, 1));
                list.Add(Text("subtitle", Fit(TextStyle.Body, c.Line2, tw), TextStyle.Body, Tone.Grey, tx, r.Text.Y + 22, tw, 20, TextAlignment.Leading, 2));
                list.Add(new Elem("stop", ElemKind.ChipBg, r.Chip, 3, Enter.Bounce, Tone: Tone.White));
                list.Add(Text("stopt", "Stop", TextStyle.Title, Tone.Black, r.Chip.X, r.Chip.Y, r.Chip.W, r.Chip.H, TextAlignment.Center, 3));
                break;
            }
            case IslandStateId.MediaCompact:
            case IslandStateId.MediaExpanded:
                if (c.Media is { } m) LayoutMedia(c, m, x, y, w, h, list, ring);
                break;
            case IslandStateId.Notification:
                LayoutNotification(c, x, y, w, h, list);
                break;
            case IslandStateId.NotifyHistory:
                LayoutHistory(c, x, y, w, h, list);
                break;
            case IslandStateId.MediaOutputs:
                LayoutOutputs(c, x, y, w, h, list);
                break;
            default:
                LayoutSense(c, x, y, w, h, list, ring);
                break;
        }
        if (c.Split && c.Watch is { } mark)
            list.Add(new Elem("bubble.watch", ElemKind.Mark, ring, 2, Enter.Bounce, mark.Count > 1 ? $"{mark.Count}" : "", TextStyle.Chip, Icon: WatchIcon(mark.When), Value: 1));
        return list;
    }

    static IconId WatchIcon(string when) => when switch
    {
        "notification" => IconId.Message,
        "download" => IconId.Download,
        "battery_below" or "battery_above" or "charger_in" or "charger_out" => IconId.Battery,
        "app_open" or "app_close" => IconId.Grid,
        "online" or "offline" => IconId.Wifi,
        "time" or "back" => IconId.Timer,
        _ => IconId.Note,
    };

    /// <summary>Phase 1 system-event layouts (real data).</summary>
    void LayoutSense(IslandContent c, float x, float y, float w, float h, List<Elem> list, Box ring)
    {
        const float pad = (float)IslandSpec.Padding;
        float v = (float)c.Value;

        if (c.Kind == ShapeKind.Compact)
        {
            // leading: icon; trailing: short text. The centre (camera area) stays empty.
            float lead = (float)IslandSpec.CompactLead, isz = Math.Min(22, h - 10);
            var (icon, tone) = c.Id switch
            {
                IslandStateId.BatterySaver => (IconId.Leaf, Tone.Amber),
                IslandStateId.NightLight => (IconId.Moon, c.Flag ? Tone.Amber : Tone.Grey),
                IslandStateId.Vpn => (IconId.Shield, c.Flag ? Tone.Green : Tone.Grey),
                IslandStateId.Airplane => (IconId.Airplane, c.Flag ? Tone.Amber : Tone.White),
                IslandStateId.WifiRadio => (IconId.Wifi, c.Flag ? Tone.Blue : Tone.Grey),
                IslandStateId.BluetoothRadio => (IconId.Bluetooth, c.Flag ? Tone.Blue : Tone.Grey),
                IslandStateId.Hotspot => (IconId.Hotspot, c.Flag ? Tone.Green : Tone.Grey),
                IslandStateId.Downloading => (IconId.Download, Tone.Blue),
                IslandStateId.ShelfCompact => (IconId.Tray, Tone.White),
                _ => (IconId.None, Tone.White),
            };
            // Wi-Fi glyph: full bars when on, slashed when off (its Flag means "off")
            bool iconFlag = c.Id == IslandStateId.WifiRadio ? !c.Flag : c.Flag;
            float iconValue = c.Id == IslandStateId.WifiRadio ? 1 : v;
            list.Add(new Elem("icon", ElemKind.Icon, new Box(x + (lead - isz) / 2 + 4, y + (h - isz) / 2, isz, isz), 0, Enter.Bounce,
                Tone: tone, Icon: icon, Value: iconValue, Flag: iconFlag));
            list.Add(Text("trail", c.Line1, TextStyle.Title, c.Flag ? tone : Tone.Grey, x + w - lead, y, lead - 6, h, TextAlignment.Center, 1, Enter.OutRight));
            // media keeps playing in the second-activity bubble while a system pill has the island
            if (c.Split && c.Media is { } bm)
                list.Add(new Elem("bubble.art", ElemKind.Art, ring, 2, Enter.Bounce, Flag: true) { Data = bm.Art });
            else if (c.Split && c.Util is { } bu) UtilBubble(bu, ring, list);   // or a running timer / stopwatch
            return;
        }

        float ix = x + pad + 6, cy = y + h / 2;
        if (c.Id is IslandStateId.Volume or IslandStateId.Brightness)
        {
            // row 1: icon + title … trailing note; row 2: slider + value
            bool vol = c.Id == IslandStateId.Volume;
            float row1 = y + pad + 1, rowH = 22;
            list.Add(new Elem("icon", ElemKind.Icon, new Box(ix, row1, rowH, rowH), 0, Enter.Bounce, Tone: Tone.White,
                Icon: vol ? IconId.Speaker : IconId.Sun, Value: v, Flag: vol && c.Flag));
            list.Add(Text("title", c.Line1, TextStyle.Title, Tone.White, ix + 30, row1, 200, rowH, TextAlignment.Leading, 0));
            if (c.Line2.Length > 0)
            {
                float right = x + w - pad - 6;
                bool night = !vol && c.Flag;
                var noteTone = night ? Tone.Amber : Tone.Grey;
                var note = Text("note", c.Line2, TextStyle.Body, noteTone, right - 220, row1, 220, rowH, TextAlignment.Trailing, 1);
                list.Add(note);
                if (night)
                    list.Add(new Elem("noteIcon", ElemKind.Icon, new Box(note.Box.X - 19, row1 + 3, 16, 16), 1, Enter.Bounce, Tone: Tone.Amber, Icon: IconId.Moon));
            }
            float barY = y + h - pad - 14, valueW = 34, barW = w - 2 * pad - 12 - valueW - 10, barH = 8;
            var track = new Box(ix, barY + (14 - barH) / 2, barW, barH);
            list.Add(new Elem("track", ElemKind.Bar, track, 2, Tone: Tone.Track));
            float fillW = Math.Max(barH, barW * Math.Clamp(v, 0, 1));
            list.Add(new Elem("fill", ElemKind.Bar, track with { W = fillW }, 2, Tone: (vol && c.Flag) ? Tone.Dim : Tone.White));
            list.Add(Text("value", c.Badge, TextStyle.Title, Tone.White, ix + barW + 10, barY - 4, valueW, 22, TextAlignment.Trailing, 3));
            return;
        }

        // generic card: icon · title / subtitle · trailing badge
        var (ic, itone, ival, iflag) = c.Id switch
        {
            IslandStateId.Charging => (IconId.Battery, Tone.Green, v, true),
            IslandStateId.FullyCharged => (IconId.Battery, Tone.Green, 1f, true),
            IslandStateId.OnBattery => (IconId.Battery, v <= 0.2f ? Tone.Red : Tone.White, v, false),
            IslandStateId.LowBattery => (IconId.Battery, Tone.Red, v, false),
            IslandStateId.WifiConnected => (IconId.Wifi, Tone.White, v, false),
            IslandStateId.EthernetConnected => (IconId.Ethernet, Tone.White, 0f, false),
            IslandStateId.Offline => (IconId.Wifi, Tone.Grey, 0f, true),
            IslandStateId.BluetoothConnected => (c.Variant == 1 ? IconId.Headphones : IconId.Bluetooth, Tone.Blue, 0f, false),
            IslandStateId.BluetoothDisconnected => (c.Variant == 1 ? IconId.Headphones : IconId.Bluetooth, Tone.Grey, 0f, false),
            IslandStateId.UsbAdded => (IconId.Drive, Tone.Green, 0f, false),
            IslandStateId.UsbRemoved => (IconId.Drive, Tone.Grey, 0f, false),
            _ => (IconId.None, Tone.White, 0f, false),
        };
        float iconSz = ic == IconId.Battery ? 40 : 34;
        var iconFg = itone is Tone.Blue or Tone.Grey ? itone : Tone.White;
        list.Add(new Elem("icon", ElemKind.Icon, new Box(ix - 2, cy - iconSz / 2, iconSz, iconSz), 0, Enter.Bounce,
            Tone: iconFg, Icon: ic, Value: ival, Flag: iflag) { AccentTone = itone });
        float tx = ix + iconSz + 12;
        float badgeW = c.Badge.Length > 0 ? Measure(TextStyle.Big, c.Badge) + 4 : 0;
        float textW = x + w - pad - 6 - badgeW - 12 - tx;
        list.Add(Text("title", c.Line1, TextStyle.Title, Tone.White, tx, cy - 21, textW, 22, TextAlignment.Leading, 1));
        if (c.Line2.Length > 0)
            list.Add(Text("subtitle", c.Line2, TextStyle.Body, Tone.Grey, tx, cy + 1, textW, 20, TextAlignment.Leading, 2));
        if (badgeW > 0)
        {
            var bt = c.Id switch
            {
                IslandStateId.Charging or IslandStateId.FullyCharged => Tone.Green,
                IslandStateId.LowBattery => Tone.Red,
                _ => Tone.White,
            };
            list.Add(Text("badge", c.Badge, TextStyle.Big, bt, x + w - pad - 6 - badgeW, cy - 15, badgeW, 30, TextAlignment.Trailing, 3));
        }
    }

    /// <summary>Text shortened with an ellipsis to fit maxW.</summary>
    public string Fit(TextStyle style, string text, float maxW)
    {
        if (Measure(style, text) <= maxW) return text;
        int lo = 0, hi = text.Length;
        while (lo < hi)
        {
            int mid = (lo + hi + 1) / 2;
            if (Measure(style, text[..mid].TrimEnd() + "…") <= maxW) lo = mid; else hi = mid - 1;
        }
        return lo == 0 ? "…" : text[..lo].TrimEnd() + "…";
    }

    /// <summary>Phase 2 media layouts (real now-playing data).</summary>
    void LayoutMedia(IslandContent c, MediaInfo m, float x, float y, float w, float h, List<Elem> list, Box ring)
    {
        if (c.Kind == ShapeKind.Compact)
        {
            // leading: artwork; trailing: waveform in the artwork's colours. The centre (camera area) stays empty.
            float lead = (float)IslandSpec.CompactLead, sz = h - 12;
            list.Add(new Elem("art", ElemKind.Art, new Box(x + (lead - sz) / 2 + 4, y + (h - sz) / 2, sz, sz), 0, Enter.OutLeft) { Data = m.Art });
            float ww = 26, wh = Math.Min(16, h - 16);
            list.Add(new Elem("wave", ElemKind.Wave, new Box(x + w - lead + (lead - ww) / 2 - 4, y + (h - wh) / 2, ww, wh), 1, Enter.OutRight,
                Flag: m.Playing) { Data = m });
            // a second player is playing too: its artwork sits in the second-activity bubble (tap it to swap)
            if (c.Split && c.Util is { } u) UtilBubble(u, ring, list);   // a running timer / stopwatch takes the bubble
            else if (c.Split && m.Other is { } o)
                list.Add(new Elem("bubble.art", ElemKind.Art, ring, 2, Enter.Bounce, Flag: true) { Data = o.Art });
            return;
        }

        var r = MediaRects.For(x, y, w, h);
        list.Add(new Elem("liquid", ElemKind.Liquid, new Box(x, y, w, h), 0, Flag: m.Playing) { Data = m });   // the song's colours, moving with it
        list.Add(new Elem("art", ElemKind.Art, r.Art, 0) { Data = m.Art });
        float tw = r.TextRight - r.TextX;
        string title = Fit(TextStyle.Title, m.Title.Length > 0 ? m.Title : m.App, tw);
        string sub = m.Artist.Length > 0 ? m.Artist : m.App;
        list.Add(Text("title", title, TextStyle.Title, Tone.White, r.TextX, r.Art.Center.Y - 21, tw, 22, TextAlignment.Leading, 1));
        list.Add(Text("artist", Fit(TextStyle.Body, sub, tw), TextStyle.Body, Tone.Grey, r.TextX, r.Art.Center.Y + 1, tw, 20, TextAlignment.Leading, 2));
        list.Add(new Elem("wave", ElemKind.Wave, r.Wave, 2, Flag: m.Playing) { Data = m });
        list.Add(new Elem("progress", ElemKind.Progress, r.Row, 3, Flag: m.Playing) { Data = m });

        list.Add(new Elem("prev", ElemKind.Icon, r.Prev, 4, Enter.Bounce, Tone: m.CanPrev ? Tone.White : Tone.Dim, Icon: IconId.Prev));
        list.Add(new Elem("pp", ElemKind.Icon, r.Play, 4, Enter.Bounce, Tone: m.CanPlayPause ? Tone.White : Tone.Dim, Icon: m.Playing ? IconId.Pause : IconId.Play));
        list.Add(new Elem("next", ElemKind.Icon, r.Next, 4, Enter.Bounce, Tone: m.CanNext ? Tone.White : Tone.Dim, Icon: IconId.Next));
        // left: switch between playing apps (lit when there is more than one); right: where the sound goes
        list.Add(new Elem("list", ElemKind.Icon, r.List, 5, Enter.Bounce, Tone: m.SessionCount > 1 ? Tone.Soft : Tone.Dim, Icon: IconId.List));
        list.Add(new Elem("out", ElemKind.Icon, r.Output, 5, Enter.Bounce, Tone: Tone.Soft, Icon: OutputIcon(m.Output)));
        // volume: Value is the level, Flag is muted (-1 = not known yet: the row stays hidden)
        if (c.Value >= 0)
            list.Add(new Elem("vol", ElemKind.Volume, r.Vol, 6, Value: (float)c.Value, Flag: c.Flag) { Data = m });
    }

    /// <summary>The output picker: ‹ Output … More, then one row per device with a check on the current one.</summary>
    void LayoutOutputs(IslandContent c, float x, float y, float w, float h, List<Elem> list)
    {
        var outs = c.Outputs ?? [];
        int n = Math.Min(IslandContent.MaxOutputRows, outs.Count);
        var r = OutputRects.For(x, y, w, h, n);
        if (c.Media is { } m) list.Add(new Elem("liquid", ElemKind.Liquid, new Box(x, y, w, h), 0, Flag: m.Playing) { Data = m });
        list.Add(new Elem("back", ElemKind.Icon, r.Back, 0, Enter.Bounce, Tone: Tone.Soft, Icon: IconId.Back));
        list.Add(Text("otitle", "Output", TextStyle.Title, Tone.White, r.Title.X, r.Title.Y, r.Title.W, r.Title.H, TextAlignment.Leading, 0));
        string more = outs.Count > n ? $"{outs.Count - n} more…" : "Sound settings";
        list.Add(Text("more", more, TextStyle.Small, Tone.Grey, r.More.X, r.More.Y, r.More.W, r.More.H, TextAlignment.Trailing, 0));
        if (n == 0)
        {
            list.Add(Text("none", "No audio output devices", TextStyle.Body, Tone.Grey, r.Title.X, y + h / 2, 240, 20, TextAlignment.Leading, 1));
            return;
        }
        for (int i = 0; i < n; i++)
        {
            var o = outs[i]; var b = r.Rows[i];
            if (o.IsDefault) list.Add(new Elem($"orow{i}", ElemKind.ChipBg, b, 1 + i, Tone: Tone.Track) { });
            list.Add(new Elem($"oicon{i}", ElemKind.Icon, new Box(b.X + 8, b.Y + 4, 20, 20), 1 + i, Enter.Bounce,
                Tone: o.IsDefault ? Tone.White : Tone.Soft, Icon: OutputIcon(o.Name)));
            list.Add(Text($"oname{i}", Fit(TextStyle.Body, o.Name, b.W - 80), TextStyle.Body, o.IsDefault ? Tone.White : Tone.Soft,
                b.X + 38, b.Y + 4, b.W - 80, 20, TextAlignment.Leading, 1 + i));
            if (o.IsDefault)
                list.Add(new Elem($"ocheck{i}", ElemKind.Icon, new Box(b.X + b.W - 28, b.Y + 5, 18, 18), 1 + i, Enter.Bounce, Tone: Tone.Blue, Icon: IconId.Check));
        }
    }

    /// <summary>Compact timer: progress ring on the left, time left on the right (orange, like Apple's).</summary>
    void LayoutUtilCompact(IslandContent c, float x, float y, float w, float h, List<Elem> list, Box ring)
    {
        if (c.Util is not { } u) return;
        float lead = (float)IslandSpec.CompactLead, sz = h - 14;
        var left = new Box(x + (lead - sz) / 2 + 4, y + (h - sz) / 2, sz, sz);
        bool timer = u.Kind == UtilKind.Timer;
        if (timer) list.Add(new Elem("uring", ElemKind.Arc, left, 0, Enter.OutLeft, Tone: Tone.Amber, Value: (float)u.Progress));
        else list.Add(new Elem("uicon", ElemKind.Icon, left, 0, Enter.OutLeft, Tone: u.Running ? Tone.Amber : Tone.Grey, Icon: IconId.Stopwatch));
        list.Add(Text("utime", TimeText.Format(u.Time, roundUp: timer), TextStyle.Title, timer ? Tone.Amber : Tone.White,
            x + w - lead - 14, y, lead + 8, h, TextAlignment.Center, 1, Enter.OutRight));
        if (c.Split && c.Media is { } bm)   // media keeps playing in the bubble
            list.Add(new Elem("bubble.art", ElemKind.Art, ring, 2, Enter.Bounce, Flag: true) { Data = bm.Art });
    }

    /// <summary>The second bubble for a running utility (beside media or a system pill).</summary>
    internal void UtilBubble(UtilView u, Box ring, List<Elem> list)
    {
        if (u.Kind == UtilKind.Timer)
            list.Add(new Elem("bubble.util", ElemKind.Arc, ring, 2, Enter.Bounce, Tone: Tone.Amber, Value: (float)u.Progress));
        else
            list.Add(new Elem("bubble.util", ElemKind.Icon, ring, 2, Enter.Bounce, Tone: u.Running ? Tone.Amber : Tone.Grey, Icon: IconId.Stopwatch));
    }

    /// <summary>System monitor: four tiles (CPU, memory, network, system drive) with live bars.</summary>
    void LayoutMonitor(IslandContent c, float x, float y, float w, float h, List<Elem> list)
    {
        const float pad = (float)IslandSpec.Padding;
        float ix = x + pad + 6, iw = w - 2 * (pad + 6), colW = (iw - 20) / 2;
        var st = c.Stats;
        static Tone Load(double f) => f >= 0.9 ? Tone.Red : f >= 0.75 ? Tone.Amber : Tone.Green;
        var tiles = new (string Label, string Value, double? Fill, string Sub)[]
        {
            ("CPU", st is null ? "…" : $"{st.Cpu * 100:0}%", st?.Cpu, ""),
            ("Memory", st is null ? "…" : $"{st.MemUsedGb:0.0} / {st.MemTotalGb:0} GB", st is null ? null : st.MemUsedGb / Math.Max(0.1, st.MemTotalGb), ""),
            ("Network", st is null ? "…" : "↓ " + Sense.SystemMonitor.Rate(st.DownBps), null, st is null ? "" : "↑ " + Sense.SystemMonitor.Rate(st.UpBps)),
            (st is null ? "Disk" : $"Disk {st.Drive}", st is null ? "…" : $"{st.DiskFreeGb:0} GB free", st is null ? null : 1 - st.DiskFreeGb / Math.Max(0.1, st.DiskTotalGb), ""),
        };
        for (int i = 0; i < tiles.Length; i++)
        {
            var t = tiles[i];
            float tx = ix + (i % 2) * (colW + 20), ty = y + pad + 4 + (i / 2) * 50;
            list.Add(Text($"mlab{i}", t.Label, TextStyle.Small, Tone.Grey, tx, ty, 90, 18, TextAlignment.Leading, i));
            list.Add(Text($"mval{i}", t.Value, TextStyle.Body, Tone.White, tx, ty - 1, colW, 20, TextAlignment.Trailing, i) with { NoRoll = true });
            var track = new Box(tx, ty + 26, colW, 6);
            if (t.Fill is { } f)
            {
                list.Add(new Elem($"mtrk{i}", ElemKind.ChipBg, track, i, Enter.Bounce, Tone: Tone.Track));
                float fw = Math.Max(6, (float)Math.Clamp(f, 0, 1) * colW);
                list.Add(new Elem($"mbar{i}", ElemKind.ChipBg, track with { W = fw }, i, Enter.Bounce, Tone: Load(f)));
            }
            else list.Add(Text($"msub{i}", t.Sub, TextStyle.Small, Tone.Grey, tx, ty + 20, colW, 18, TextAlignment.Trailing, i) with { NoRoll = true });
        }
    }

    /// <summary>
    /// Phase 6 AI states (from the design draft): colour only while Bolt listens, thinks or speaks; amber while it
    /// waits for your OK; green tick for done, red for failed, grey for cancelled.
    /// </summary>
    void LayoutAi(IslandContent c, float x, float y, float w, float h, List<Elem> list)
    {
        const float pad = (float)IslandSpec.Padding;
        if (c.Kind == ShapeKind.Compact)
        {
            float lead = (float)IslandSpec.CompactLead, sz = h - 12;
            var left = new Box(x + (lead - sz) / 2 + 4, y + (h - sz) / 2, sz, sz);
            list.Add(new Elem("orb", ElemKind.Orb, left, 0, Enter.Bounce, Value: c.Id == IslandStateId.AiWake ? 1.6f : 1, Flag: true));
            if (c.Id == IslandStateId.AiListening)
            {
                float bw = 30, bh = Math.Min(18, h - 14);
                list.Add(new Elem("vbars", ElemKind.VoiceBars, new Box(x + w - lead + (lead - bw) / 2 - 4, y + (h - bh) / 2, bw, bh), 1, Enter.OutRight, Flag: true));
            }
            else list.Add(Text("aitrail", "Bolt", TextStyle.Title, Tone.White, x + w - lead, y, lead - 6, h, TextAlignment.Center, 1, Enter.OutRight));
            return;
        }
        var r = AiRects.For(x, y, w, h);
        switch (c.Id)
        {
            case IslandStateId.AiDone: CircleButton("orb", r.Orb, IconId.Check, Tone.GreenFill, Tone.Green, 0, list); break;
            case IslandStateId.AiFailed: CircleButton("orb", r.Orb, IconId.Close, Tone.Red, Tone.White, 0, list); break;
            case IslandStateId.AiCancelled: CircleButton("orb", r.Orb, IconId.Close, Tone.Track, Tone.Grey, 0, list); break;
            default:
                float speed = c.Id switch { IslandStateId.AiThinking => 0.35f, IslandStateId.AiConfirm => 0.5f, _ => 1 };
                list.Add(new Elem("orb", ElemKind.Orb, r.Orb, 0, Enter.Bounce, Tone: c.Id == IslandStateId.AiConfirm ? Tone.Amber : Tone.White, Value: speed, Flag: true));
                break;
        }
        bool bars = c.Id == IslandStateId.AiSpeaking;
        float tw = (bars ? r.Bars.X - 10 : x + w - pad - 6) - r.Text.X;
        var titleTone = c.Id switch { IslandStateId.AiConfirm => Tone.Amber, IslandStateId.AiCancelled => Tone.Grey, _ => Tone.White };
        if (c.Line2.Length == 0)
            list.Add(Text("aititle", Fit(TextStyle.Title, c.Line1, tw), TextStyle.Title, titleTone, r.Text.X, r.Orb.Y, tw, r.Orb.H, TextAlignment.Leading, 1));
        else
        {
            list.Add(Text("aititle", Fit(TextStyle.Title, c.Line1, tw), TextStyle.Title, titleTone, r.Text.X, r.Text.Y, tw, 22, TextAlignment.Leading, 1));
            list.Add(Text("aisub", Fit(TextStyle.Body, c.Line2, tw), TextStyle.Body, Tone.Grey, r.Text.X, r.Text.Y + 22, tw, 20, TextAlignment.Leading, 2));
        }
        if (bars) list.Add(new Elem("vbars", ElemKind.VoiceBars, r.Bars, 3, Enter.Bounce, Flag: true));
        if (c.Id == IslandStateId.AiConfirm)
        {
            list.Add(new Elem("aiok", ElemKind.ChipBg, r.Allow, 3, Enter.Bounce, Tone: Tone.AmberFill));
            list.Add(Text("aiokt", "Allow", TextStyle.Title, Tone.Amber, r.Allow.X, r.Allow.Y, r.Allow.W, r.Allow.H, TextAlignment.Center, 3));
            list.Add(new Elem("aino", ElemKind.ChipBg, r.Cancel, 3, Enter.Bounce, Tone: Tone.Track));
            list.Add(Text("ainot", "Cancel", TextStyle.Title, Tone.White, r.Cancel.X, r.Cancel.Y, r.Cancel.W, r.Cancel.H, TextAlignment.Center, 3));
        }
    }

    /// <summary>Download / screenshot / calendar / drop-zone card: picture or glyph on the left, two lines, a chip on the right.</summary>
    void LayoutFileCard(IslandContent c, float x, float y, float w, float h, List<Elem> list)
    {
        var r = UtilRects.FileCard(x, y, w, h);
        var glyph = c.Id switch
        {
            IslandStateId.CalendarAlert => IconId.Calendar,
            IslandStateId.DropZone => IconId.Tray,
            _ => c.Variant == 1 ? IconId.Camera : IconId.Download,
        };
        if (c.Icon is not null)
            list.Add(new Elem("fthumb", ElemKind.Art, r.Thumb, 0, Enter.Bounce) { Data = c.Icon });
        else
            CircleButton("fthumb", r.Thumb, glyph, Tone.AmberFill, Tone.Amber, 0, list);
        bool chip = c.Id == IslandStateId.FileSaved;
        float tw = (chip ? r.Chip.X - 10 : x + w - 20) - r.Text.X;
        list.Add(Text("ftitle", Fit(TextStyle.Title, c.Line1, tw), TextStyle.Title, Tone.White, r.Text.X, r.Text.Y, tw, 22, TextAlignment.Leading, 1));
        list.Add(Text("fsub", Fit(TextStyle.Body, c.Line2, tw), TextStyle.Body, Tone.Grey, r.Text.X, r.Text.Y + 22, tw, 20, TextAlignment.Leading, 2));
        if (chip)
        {
            list.Add(new Elem("fchip", ElemKind.ChipBg, r.Chip, 3, Enter.Bounce, Tone: Tone.Track));
            list.Add(Text("fchipt", "Show", TextStyle.Body, Tone.White, r.Chip.X, r.Chip.Y, r.Chip.W, r.Chip.H, TextAlignment.Center, 3));
        }
    }

    /// <summary>Launcher: pinned app icons in a row; "Edit" opens Settings.</summary>
    void LayoutLauncher(IslandContent c, float x, float y, float w, float h, List<Elem> list)
    {
        var apps = c.Apps ?? [];
        var r = OutputRects.For(x, y, w, h, 0);
        var glyph = c.Id == IslandStateId.Shelf ? IconId.Tray : IconId.Grid;
        list.Add(new Elem("aicon", ElemKind.Icon, new Box(r.Back.X + 1, r.Back.Y + 1, 20, 20), 0, Enter.Bounce, Tone: Tone.Amber, Icon: glyph));
        list.Add(Text("atitle", c.Line1, TextStyle.Title, Tone.White, r.Title.X, r.Title.Y, 200, r.Title.H, TextAlignment.Leading, 0));
        list.Add(Text("aedit", c.Line2, TextStyle.Body, Tone.Amber, r.More.X, r.More.Y, r.More.W, r.More.H, TextAlignment.Trailing, 0));
        if (apps.Count == 0)
        {
            list.Add(Text("anone", c.Line3, TextStyle.Body, Tone.Grey, r.Back.X + 2, y + h / 2 + 2, w - 60, 20, TextAlignment.Leading, 1));
            return;
        }
        var slots = UtilRects.AppSlots(x, y, w, h, apps.Count);
        for (int i = 0; i < apps.Count; i++)
        {
            var a = apps[i]; var b = slots[i];
            var ib = new Box(b.Center.X - 20, b.Y, 40, 40);
            if (a.Icon is not null) list.Add(new Elem($"app{i}", ElemKind.Art, ib, 1 + i, Enter.Bounce) { Data = a.Icon });
            else AppIcon($"app{i}", null, a.Name, ib, 1 + i, list);
            list.Add(Text($"appn{i}", Fit(TextStyle.Small, a.Name, b.W + 6), TextStyle.Small, Tone.Grey, b.X - 3, b.Y + 44, b.W + 6, 16, TextAlignment.Center, 1 + i));
        }
    }

    /// <summary>Clipboard history / notes: icon + title, an action on the right, up to four rows (the wheel scrolls).</summary>
    void LayoutList(IslandContent c, float x, float y, float w, float h, List<Elem> list)
    {
        var rows = c.Rows ?? [];
        int off = Math.Clamp((int)c.Value, 0, Math.Max(0, rows.Count - 1));
        int n = Math.Clamp(rows.Count - off, 0, IslandContent.MaxOutputRows);
        var r = OutputRects.For(x, y, w, h, n);
        bool watching = c.Id == IslandStateId.Watching;
        var icon = watching ? WatchIcon(c.Watch?.When ?? "") : c.Id == IslandStateId.Notes ? IconId.Note : IconId.Clipboard;
        list.Add(new Elem("licon", ElemKind.Icon, new Box(r.Back.X + 1, r.Back.Y + 1, 20, 20), 0, Enter.Bounce, Tone: Tone.Amber, Icon: icon, Value: 1));
        string title = rows.Count > IslandContent.MaxOutputRows ? $"{c.Line1}  {off + 1}–{off + n} of {rows.Count}" : c.Line1;
        list.Add(Text("ltitle", title, TextStyle.Title, Tone.White, r.Title.X, r.Title.Y, 240, r.Title.H, TextAlignment.Leading, 0));
        list.Add(Text("laction", c.Line2, TextStyle.Body, Tone.Amber, r.More.X, r.More.Y, r.More.W, r.More.H, TextAlignment.Trailing, 0));
        if (n == 0)
        {
            list.Add(Text("lnone", c.Line3, TextStyle.Body, Tone.Grey, r.Back.X + 2, r.Title.Y + 34, w - 60, 20, TextAlignment.Leading, 1));
            return;
        }
        for (int i = 0; i < n; i++)
        {
            int k = off + i; var row = rows[k]; var b = r.Rows[i];
            float tw = b.W - 16 - 66;
            // keyed by item, so scrolling glides the rows instead of replacing them
            list.Add(Text($"lrow{k}", Fit(TextStyle.Body, row.Text, tw), TextStyle.Body, row.Dim ? Tone.Grey : Tone.White, b.X + 10, b.Y + 4, tw, 20, TextAlignment.Leading, 1 + i));
            if (watching) { list.Add(new Elem($"lstop{k}", ElemKind.Icon, new Box(b.X + b.W - 24, b.Y + 6, 16, 16), 1 + i, Tone: Tone.Grey, Icon: IconId.Close)); continue; }
            list.Add(Text($"ldet{k}", row.Detail, TextStyle.Small, row.Accent ? Tone.Green : Tone.Grey, b.X + b.W - 70, b.Y + 6, 62, 16, TextAlignment.Trailing, 1 + i));
        }
    }

    /// <summary>Timer setup, running timer, timer done and stopwatch cards.</summary>
    void LayoutUtil(IslandContent c, float x, float y, float w, float h, List<Elem> list)
    {
        const float pad = (float)IslandSpec.Padding;
        var r = UtilRects.For(x, y, w, h);
        switch (c.Id)
        {
            case IslandStateId.TimerSetup:
            {
                int min = (int)c.Value;
                list.Add(Text("stime", TimeText.Format(TimeSpan.FromMinutes(min)), TextStyle.Time, Tone.Amber, x + pad + 6, y + pad - 2, 220, 44, TextAlignment.Leading, 0));
                list.Add(new Elem("sstart", ElemKind.ChipBg, r.Start, 1, Enter.Bounce, Tone: Tone.GreenFill));
                list.Add(Text("sstartt", "Start", TextStyle.Title, Tone.Green, r.Start.X, r.Start.Y, r.Start.W, r.Start.H, TextAlignment.Center, 1));
                for (int i = 0; i < r.Presets.Length; i++)
                {
                    int m = UtilRects.PresetMinutes[i]; var b = r.Presets[i];
                    list.Add(new Elem($"pre{i}", ElemKind.ChipBg, b, 2 + i, Enter.Bounce, Tone: m == min ? Tone.AmberFill : Tone.Track));
                    list.Add(Text($"pret{i}", m >= 60 ? $"{m / 60} h" : $"{m} min", TextStyle.Small, m == min ? Tone.Amber : Tone.White, b.X, b.Y, b.W, b.H, TextAlignment.Center, 2 + i));
                }
                list.Add(Text("shint", "Scroll to change", TextStyle.Small, Tone.Grey, r.Start.X - 162, r.Start.Y, 150, r.Start.H, TextAlignment.Trailing, 4));
                break;
            }
            case IslandStateId.TimerExpanded when c.Util is { } u:
                list.Add(new Elem("uring", ElemKind.Arc, r.Ring, 0, Enter.Bounce, Tone: Tone.Amber, Value: (float)u.Progress));
                list.Add(Text("utime", TimeText.Format(u.Time, roundUp: true), TextStyle.Time, Tone.Amber, r.Time.X, r.Time.Y, r.Time.W, r.Time.H, TextAlignment.Leading, 1));
                list.Add(Text("ulabel", $"Timer · {u.Label}", TextStyle.Small, Tone.Grey, r.Label.X, r.Label.Y, r.Label.W, r.Label.H, TextAlignment.Leading, 1));
                list.Add(new Elem("uchip", ElemKind.ChipBg, r.Chip, 2, Enter.Bounce, Tone: Tone.Track));
                list.Add(Text("uchipt", "+1 min", TextStyle.Body, Tone.White, r.Chip.X, r.Chip.Y, r.Chip.W, r.Chip.H, TextAlignment.Center, 2));
                CircleButton("umain", r.Main, u.Running ? IconId.Pause : IconId.Play, Tone.AmberFill, Tone.Amber, 3, list);
                CircleButton("uside", r.Side, IconId.Close, Tone.Track, Tone.White, 3, list);
                break;
            case IslandStateId.StopwatchExpanded when c.Util is { } u:
                list.Add(new Elem("uicon", ElemKind.Icon, new Box(r.Ring.X + 4, r.Ring.Y + 4, 48, 48), 0, Enter.Bounce, Tone: u.Running ? Tone.Amber : Tone.Grey, Icon: IconId.Stopwatch));
                list.Add(Text("utime", TimeText.Format(u.Time, tenths: true), TextStyle.Time, Tone.White, r.Time.X, r.Time.Y, r.Time.W, r.Time.H, TextAlignment.Leading, 1) with { NoRoll = u.Running });
                list.Add(Text("ulabel", u.Lap is { } lap ? $"{u.Label} · {TimeText.Format(lap, tenths: true)}" : u.Label, TextStyle.Small, Tone.Grey, r.Label.X, r.Label.Y, r.Label.W, r.Label.H, TextAlignment.Leading, 1));
                list.Add(new Elem("uchip", ElemKind.ChipBg, r.Chip, 2, Enter.Bounce, Tone: u.Running ? Tone.Track : Tone.Placeholder));
                list.Add(Text("uchipt", "Lap", TextStyle.Body, u.Running ? Tone.White : Tone.Dim, r.Chip.X, r.Chip.Y, r.Chip.W, r.Chip.H, TextAlignment.Center, 2));
                CircleButton("umain", r.Main, u.Running ? IconId.Pause : IconId.Play, u.Running ? Tone.AmberFill : Tone.GreenFill, u.Running ? Tone.Amber : Tone.Green, 3, list);
                CircleButton("uside", r.Side, IconId.Close, Tone.Track, Tone.White, 3, list);
                break;
            case IslandStateId.TimerDone:
            {
                float ix = x + pad + 6;
                CircleButton("dicon", new Box(ix, y + (h - 44) / 2, 44, 44), IconId.Timer, Tone.AmberFill, Tone.Amber, 0, list);
                list.Add(Text("dtitle", c.Line1, TextStyle.Title, Tone.White, ix + 58, y + h / 2 - 22, 200, 22, TextAlignment.Leading, 1));
                list.Add(Text("dsub", c.Line2, TextStyle.Body, Tone.Grey, ix + 58, y + h / 2, 200, 20, TextAlignment.Leading, 2));
                var dis = new Box(x + w - pad - 6 - 96, y + (h - 32) / 2, 96, 32);
                list.Add(new Elem("dbtn", ElemKind.ChipBg, dis, 3, Enter.Bounce, Tone: Tone.AmberFill));
                list.Add(Text("dbtnt", "Dismiss", TextStyle.Title, Tone.Amber, dis.X, dis.Y, dis.W, dis.H, TextAlignment.Center, 3));
                break;
            }
        }
    }

    void CircleButton(string key, Box b, IconId icon, Tone bg, Tone fg, int order, List<Elem> list)
    {
        list.Add(new Elem(key, ElemKind.ChipBg, b, order, Enter.Bounce, Tone: bg));
        float n = b.W * 0.46f;
        list.Add(new Elem(key + "i", ElemKind.Icon, new Box(b.Center.X - n / 2, b.Center.Y - n / 2, n, n), order, Enter.Bounce, Tone: fg, Icon: icon));
    }

    /// <summary>Phase 4: one notification — app icon · app name (+n) … now / title / body.</summary>
    void LayoutNotification(IslandContent c, float x, float y, float w, float h, List<Elem> list)
    {
        const float pad = (float)IslandSpec.Padding;
        float ix = x + pad + 6, right = x + w - pad - 6;
        var icon = new Box(ix, y + (h - 40) / 2, 40, 40);
        AppIcon("nicon", c.Icon, c.Line1, icon, 0, list);
        float tx = icon.X + icon.W + 12, tw = right - tx;
        string app = Fit(TextStyle.Small, c.Line1, tw - 60);
        list.Add(Text("napp", app, TextStyle.Small, Tone.Grey, tx, y + 11, tw - 60, 16, TextAlignment.Leading, 1));
        if (c.Badge.Length > 0)
            list.Add(Text("nmore", c.Badge, TextStyle.Small, Tone.Blue, tx + Measure(TextStyle.Small, app) + 6, y + 11, 40, 16, TextAlignment.Leading, 1));
        list.Add(Text("nwhen", "now", TextStyle.Small, Tone.Grey, right - 50, y + 11, 50, 16, TextAlignment.Trailing, 1));
        list.Add(Text("ntitle", Fit(TextStyle.Title, c.Line2, tw), TextStyle.Title, Tone.White, tx, y + 28, tw, 22, TextAlignment.Leading, 2));
        if (c.Line3.Length > 0)
            list.Add(Text("nbody", Fit(TextStyle.Body, c.Line3, tw), TextStyle.Body, c.Flag ? Tone.Dim : Tone.Grey, tx, y + 50, tw, 20, TextAlignment.Leading, 3));
    }

    /// <summary>Phase 4: recent notifications (newest first), up to 4 rows; "Clear" on the right of the header.</summary>
    void LayoutHistory(IslandContent c, float x, float y, float w, float h, List<Elem> list)
    {
        var items = c.History ?? [];
        int n = Math.Min(IslandContent.MaxOutputRows, items.Count);
        var r = OutputRects.For(x, y, w, h, n);
        list.Add(Text("htitle", "Notifications", TextStyle.Title, Tone.White, r.Back.X + 2, r.Title.Y, 200, r.Title.H, TextAlignment.Leading, 0));
        list.Add(Text("hclear", items.Count > 0 ? "Clear" : "", TextStyle.Small, Tone.Grey, r.More.X, r.More.Y, r.More.W, r.More.H, TextAlignment.Trailing, 0));
        if (n == 0)
        {
            list.Add(Text("hnone", "Nothing new", TextStyle.Body, Tone.Grey, r.Back.X + 2, y + h / 2 - 2, 240, 20, TextAlignment.Leading, 1));
            return;
        }
        for (int i = 0; i < n; i++)
        {
            var it = items[i]; var b = r.Rows[i];
            AppIcon($"hicon{i}", it.Icon, it.App, new Box(b.X + 8, b.Y + 4, 20, 20), 1 + i, list);
            string when = Ago(it.Time);
            float tw = b.W - 38 - 56;
            string line = it.Title.Length > 0 && it.Title != it.App ? $"{it.App} · {it.Title}" : it.App;
            list.Add(Text($"hline{i}", Fit(TextStyle.Body, line, tw), TextStyle.Body, Tone.White, b.X + 38, b.Y + 4, tw, 20, TextAlignment.Leading, 1 + i));
            list.Add(Text($"hwhen{i}", when, TextStyle.Small, Tone.Grey, b.X + b.W - 58, b.Y + 6, 50, 16, TextAlignment.Trailing, 1 + i));
        }
    }

    /// <summary>The app's own icon from Windows, or its initial on a grey tile if it has none.</summary>
    void AppIcon(string key, Artwork? icon, string app, Box b, int order, List<Elem> list)
    {
        if (icon is not null) { list.Add(new Elem(key, ElemKind.Art, b, order, Enter.Bounce) { Data = icon }); return; }
        list.Add(new Elem(key + ".bg", ElemKind.ChipBg, b, order, Enter.Bounce, Tone: Tone.Track));
        string initial = app.Length > 0 ? char.ToUpperInvariant(app[0]).ToString() : "•";
        list.Add(Text(key + ".t", initial, b.W > 30 ? TextStyle.Big : TextStyle.Small, Tone.White, b.X, b.Y, b.W, b.H, TextAlignment.Center, order));
    }

    static string Ago(DateTime t)
    {
        var d = DateTime.Now - t;
        return d.TotalMinutes < 1 ? "now" : d.TotalMinutes < 60 ? $"{(int)d.TotalMinutes}m" : t.ToString("t");
    }

    /// <summary>Headphones for Bluetooth/headsets, a laptop for built-in speakers, a speaker otherwise.</summary>
    static IconId OutputIcon(string device)
    {
        string d = device.ToLowerInvariant();
        if (d.Contains("head") || d.Contains("bud") || d.Contains("airpod") || d.Contains("hands-free") || d.Contains("ear")) return IconId.Headphones;
        if (d.Contains("realtek") || d.Contains("speakers (") || d.Contains("internal") || d.Contains("built-in")) return IconId.Laptop;
        return IconId.Speaker;
    }

    // ------------------------------------------------------------------ live media drawing
    double _clock, _liqPhase;
    /// <summary>The island's current outline (renderer sets it each frame); the liquid background fills it.</summary>
    public ID2D1Geometry? IslandShape { get; set; }
    float _level;
    readonly Dictionary<int, (ID2D1Bitmap1 bmp, ID2D1BitmapBrush1 brush)> _art = new();
    /// <summary>One song's liquid colours: three blob brushes, the base tint, and how dark the readability veil must be.</summary>
    sealed class LiquidSet(int version, List<ID2D1RadialGradientBrush> blobs, Color4 tint, float veil) : IDisposable
    {
        public readonly int Version = version;
        public readonly List<ID2D1RadialGradientBrush> Blobs = blobs;
        public readonly Color4 Tint = tint;
        public readonly float Veil = veil;
        public void Dispose() { foreach (var g in Blobs) g.Dispose(); }
    }
    LiquidSet? _liqNow, _liqOld;
    float _liqFade = 1;              // 0 → 1 while the old song's colours fade into the new one's
    float _beatPulse, _loud, _dt;
    Vector4 _waveCol = new(1, 1, 1, 1);   // the waveform's tint, eased toward the new song's colour         // 1 on a beat, decaying; overall loudness
    readonly float[] _blobAmp = new float[3];   // bass, vocals, highs → the three blobs

    readonly float[] _bands = new float[Sense.AudioSpectrum.Bands], _bandIn = new float[Sense.AudioSpectrum.Bands];
    readonly float[] _bandVel = new float[Sense.AudioSpectrum.Bands];
    bool _hasBands;
    // which band each bar shows: the beat (bass) and the vocals in the middle, where Apple's bars bounce most
    static readonly int[] BarBand = [1, 2, 0, 3, 4, 5];
    static readonly float[] BarWeight = [0.78f, 0.92f, 1f, 1f, 0.9f, 0.72f];

    /// <summary>Advance the media clock (renderer, once per frame). level = smoothed output peak 0–1.</summary>
    public void Tick(double dt, float level, bool playing)
    {
        _clock += dt;
        float vTarget = Core.VoiceLevel.Value;
        _voiceShown += (vTarget - _voiceShown) * (float)Math.Min(1, dt * (vTarget > _voiceShown ? 18 : 6));   // quick up, slower down
        _dt = (float)dt;
        _level = level;
        // the song's frequency bands drive the waveform bars and the liquid; beats kick both
        double beatAge = 99; float loud = 0;
        _hasBands = playing && Sense.AudioSpectrum.Instance.Read(_bandIn, out beatAge, out loud);
        float pulse = _hasBands && beatAge < 1 ? (float)Math.Exp(-beatAge / 0.2) : 0;
        _beatPulse = Math.Max(pulse, _beatPulse - (float)dt * 4);
        _loud += ((_hasBands ? loud : level) - _loud) * (float)Math.Min(1, dt * 6);
        if (playing) _liqPhase += dt * (0.18 + 0.55 * _loud + 0.9 * _beatPulse);
        float[] tgt = _hasBands ? [_bandIn[0], (_bandIn[2] + _bandIn[3]) / 2, (_bandIn[4] + _bandIn[5]) / 2] : [level, level, level];
        for (int i = 0; i < 3; i++) _blobAmp[i] += (tgt[i] - _blobAmp[i]) * (float)Math.Min(1, dt * (tgt[i] > _blobAmp[i] ? 14 : 4));
        if (_liqFade < 1) { _liqFade = Math.Min(1, _liqFade + (float)dt / 0.8f); if (_liqFade >= 1) { _liqOld?.Dispose(); _liqOld = null; } }
        // each bar is a small spring toward its band: fast, with a slight bounce (Apple's bars feel springy)
        float step = (float)Math.Min(dt, 1 / 30.0);
        for (int i = 0; i < _bands.Length; i++)
        {
            float t = _hasBands ? _bandIn[i] : 0;
            const float k = 520, damp = 30;   // ~0.66 damping ratio
            _bandVel[i] += (k * (t - _bands[i]) - damp * _bandVel[i]) * step;
            _bands[i] = Math.Clamp(_bands[i] + _bandVel[i] * step, 0, 1.1f);
        }
    }

    ID2D1BitmapBrush1? ArtBrush(Artwork a)
    {
        if (_art.TryGetValue(a.Version, out var hit)) return hit.brush;
        if (_art.Count >= 16)   // album art, bubble art, notification and app icons
        {
            int oldest = _art.Keys.Min();
            _art[oldest].brush.Dispose(); _art[oldest].bmp.Dispose(); _art.Remove(oldest);
        }
        unsafe
        {
            fixed (byte* p = a.Bgra)
            {
                var bmp = _ctx.CreateBitmap(new SizeI(a.Size, a.Size), (IntPtr)p, (uint)(a.Size * 4),
                    new BitmapProperties1(new Vortice.DCommon.PixelFormat(Vortice.DXGI.Format.B8G8R8A8_UNorm, Vortice.DCommon.AlphaMode.Premultiplied)));
                var brush = _ctx.CreateBitmapBrush(bmp, new BitmapBrushProperties1 { ExtendModeX = ExtendMode.Clamp, ExtendModeY = ExtendMode.Clamp, InterpolationMode = InterpolationMode.Linear });
                _art[a.Version] = (bmp, brush);
                return brush;
            }
        }
    }

    static Color4 C(uint argb, float alpha = 1, float k = 1) =>
        new(((argb >> 16) & 0xFF) / 255f * k, ((argb >> 8) & 0xFF) / 255f * k, (argb & 0xFF) / 255f * k, alpha);

    void DrawArt(ID2D1DeviceContext ctx, Elem e, Box b)
    {
        bool circle = e.Flag;
        if (circle)
        {
            float rr = b.W / 2 * 1.42f;   // the bubble ring box is ~half the bubble; artwork fills most of it
            b = new Box(b.Center.X - rr, b.Center.Y - rr, 2 * rr, 2 * rr);
        }
        float rad = circle ? b.W / 2 : b.W * 0.2f;
        var shape = new RoundedRectangle(new System.Drawing.RectangleF(b.X, b.Y, b.W, b.H), rad, rad);
        if (e.Data is Artwork a && ArtBrush(a) is { } brush)
        {
            brush.Transform = Matrix3x2.CreateScale(b.W / a.Size, b.H / a.Size) * Matrix3x2.CreateTranslation(b.X, b.Y);
            ctx.FillRoundedRectangle(shape, brush);
        }
        else
        {
            ctx.FillRoundedRectangle(shape, _brush[Tone.Placeholder]);
            float n = b.W * 0.56f;
            _icons.Draw(ctx, IconId.Music, new Box(b.Center.X - n / 2, b.Center.Y - n / 2, n, n), _brush[Tone.Grey], _brush[Tone.Dim], _brush[Tone.Grey], 0, false);
        }
    }

    /// <summary>Level-driven bars: height follows the real output peak, each bar on its own phase so they don't move in lockstep.</summary>
    void DrawWave(ID2D1DeviceContext ctx, Elem e, Box b)
    {
        var m = e.Data as MediaInfo;
        var pal = m?.Art?.Palette;
        int n = Sense.AudioSpectrum.Bands;   // one bar per band (order in BarBand)
        float bw = b.W / (n + (n - 1) * 0.8f), gap = bw * 0.8f;
        uint accent = pal is null ? 0xFFFFFFFF : Accent(pal);
        var target = C(accent);
        _waveCol = Vector4.Lerp(_waveCol, new Vector4(target.R, target.G, target.B, 1), Math.Min(1, _dt * 4));   // ~0.8 s crossfade
        uint eased = 0xFF000000 | (uint)(_waveCol.X * 255) << 16 | (uint)(_waveCol.Y * 255) << 8 | (uint)(_waveCol.Z * 255);
        for (int i = 0; i < n; i++)
        {
            double amp;
            if (!e.Flag) amp = 0;
            else if (_hasBands) amp = 0.1 + 0.9 * Math.Clamp(_bands[BarBand[i]] * BarWeight[i], 0, 1);
            else
            {
                // no spectrum (capture unavailable): fall back to the overall level with a gentle wobble
                double wob = 0.5 + 0.5 * Math.Sin(_clock * (7.1 + i * 2.3) + i * 1.7) * Math.Sin(_clock * (3.3 + i * 0.9) + i);
                amp = 0.18 + 0.82 * Math.Clamp(_level * 1.25, 0, 1) * (0.35 + 0.65 * wob);
            }
            float bh = Math.Max(bw, (float)(b.H * amp));
            float bx = b.X + i * (bw + gap), by = b.Y + (b.H - bh) / 2;
            // the song's colour; taller bars glow a little brighter
            _dyn.Color = Lighten(eased, 0.05f + 0.3f * (float)amp, e.Flag ? 0.75f + 0.25f * (float)amp : 0.5f);
            ctx.FillRoundedRectangle(new RoundedRectangle(new System.Drawing.RectangleF(bx, by, bw, bh), bw / 2, bw / 2), _dyn);
        }
    }

    /// <summary>elapsed · bar · −remaining: a white bar on grey, as on Apple's island.</summary>
    void DrawProgress(ID2D1DeviceContext ctx, Elem e, Box b)
    {
        if (e.Data is not MediaInfo m) return;
        const float barH = 5, tw = MediaRects.TimeW;
        var bar = new Box(b.X + tw + 6, b.Y + 4.5f, b.W - 2 * (tw + 6), barH);
        bool timeline = m.Duration > TimeSpan.Zero;
        if (!timeline) { bar = b with { Y = b.Y + 4.5f, H = barH }; }
        ctx.FillRoundedRectangle(new RoundedRectangle(new System.Drawing.RectangleF(bar.X, bar.Y, bar.W, barH), barH / 2, barH / 2), _brush[Tone.Track]);
        if (!timeline) return;   // live stream, VLC 3, or an app without a timeline
        var pos = m.PositionNow();
        float f = (float)Math.Clamp(pos.TotalSeconds / m.Duration.TotalSeconds, 0, 1);
        _dyn.Color = new Color4(1, 1, 1, 0.85f);
        if (f > 0) ctx.FillRoundedRectangle(new RoundedRectangle(new System.Drawing.RectangleF(bar.X, bar.Y, Math.Max(barH, bar.W * f), barH), barH / 2, barH / 2), _dyn);
        string a = Clock(pos), r = "−" + Clock(m.Duration - pos);
        DrawText(ctx, a, TextStyle.Small, Tone.Grey, b.X, b.Y, b.H);
        DrawText(ctx, r, TextStyle.Small, Tone.Grey, b.X + b.W - Measure(TextStyle.Small, r), b.Y, b.H);
    }

    /// <summary>🔈 ━━━━── 🔊 — white fill like the progress bar, dimmed while muted.</summary>
    void DrawVolume(ID2D1DeviceContext ctx, Elem e, Box b)
    {
        const float barH = 5;
        var bar = new Box(b.X + 24, b.Y + b.H / 2 - barH / 2, b.W - 48, barH);
        _icons.Draw(ctx, IconId.Speaker, new Box(b.X, b.Y, 16, 16), _brush[Tone.Grey], _brush[Tone.Dim], _brush[Tone.Grey], 0, e.Flag);
        _icons.Draw(ctx, IconId.Speaker, new Box(b.X + b.W - 16, b.Y, 16, 16), _brush[Tone.Grey], _brush[Tone.Dim], _brush[Tone.Grey], 1, false);
        ctx.FillRoundedRectangle(new RoundedRectangle(new System.Drawing.RectangleF(bar.X, bar.Y, bar.W, barH), barH / 2, barH / 2), _brush[Tone.Track]);
        float f = Math.Clamp(e.Value, 0, 1);
        _dyn.Color = new Color4(1, 1, 1, e.Flag ? 0.3f : 0.85f);
        if (f > 0) ctx.FillRoundedRectangle(new RoundedRectangle(new System.Drawing.RectangleF(bar.X, bar.Y, Math.Max(barH, bar.W * f), barH), barH / 2, barH / 2), _dyn);
    }

    /// <summary>The artwork's most vivid colour (Apple tints the waveform with one colour from the cover).</summary>
    static uint Accent(uint[] pal)
    {
        uint best = pal[0]; float bestScore = -1;
        foreach (var p in pal)
        {
            float r = (p >> 16 & 0xFF) / 255f, g = (p >> 8 & 0xFF) / 255f, b = (p & 0xFF) / 255f;
            float max = Math.Max(r, Math.Max(g, b)), min = Math.Min(r, Math.Min(g, b));
            float score = (max - min) * (0.4f + max);   // saturated and not too dark
            if (score > bestScore) { bestScore = score; best = p; }
        }
        return best;
    }

    static Color4 Lighten(uint argb, float t, float alpha = 1)
    {
        var c = C(argb);
        return new Color4(c.R + (1 - c.R) * t, c.G + (1 - c.G) * t, c.B + (1 - c.B) * t, alpha);
    }

    static string Clock(TimeSpan t) => t.TotalHours >= 1 ? $"{(int)t.TotalHours}:{t.Minutes:00}:{t.Seconds:00}" : $"{(int)t.TotalMinutes}:{t.Seconds:00}";

    /// <summary>
    /// Liquid colours from the artwork: three soft blobs, one each for the bass, the vocals and the highs, drifting
    /// faster when the song is loud and swelling on each beat. A new song's colours crossfade in over 0.8 s. A dark veil
    /// on top keeps white text readable: it is made dark enough for the brightest colour on the cover.
    /// </summary>
    void DrawLiquid(ID2D1DeviceContext ctx, Elem e, Box b)
    {
        var art = (e.Data as MediaInfo)?.Art;
        if (art?.Palette is not { Length: > 0 } pal) { if (_liqNow is not null) { _liqOld?.Dispose(); _liqOld = _liqNow; _liqNow = null; _liqFade = 0; } }
        else if (_liqNow?.Version != art.Version)
        {
            _liqOld?.Dispose();
            _liqOld = _liqNow;
            _liqNow = MakeLiquid(ctx, art.Version, pal);
            _liqFade = _liqOld is null ? 1 : 0;
        }
        var shape = IslandShape;
        var rect = new Rect(b.X, b.Y, b.W, b.H);
        void Fill(ID2D1Brush br) { if (shape is not null) ctx.FillGeometry(shape, br); else ctx.FillRectangle(rect, br); }

        float f = _liqFade * _liqFade * (3 - 2 * _liqFade);
        if (_liqOld is not null && f < 1) DrawLiquidSet(_liqOld, 1 - f, b, Fill, e.Flag);
        if (_liqNow is not null) DrawLiquidSet(_liqNow, _liqOld is null ? 1 : f, b, Fill, e.Flag);
    }

    void DrawLiquidSet(LiquidSet set, float opacity, Box b, Action<ID2D1Brush> fill, bool playing)
    {
        _dyn.Color = new Color4(set.Tint.R, set.Tint.G, set.Tint.B, set.Tint.A * opacity);
        fill(_dyn);
        double t = _liqPhase;
        for (int i = 0; i < set.Blobs.Count; i++)
        {
            var g = set.Blobs[i];
            double ph = i * 2.09;
            float amp = playing ? _blobAmp[i] : 0.3f;
            float swell = 1 + 0.18f * amp + (i == 0 ? 0.16f : 0.07f) * _beatPulse;   // the bass blob kicks hardest
            g.Center = new Vector2(b.X + b.W * (0.5f + 0.38f * (float)Math.Cos(t * (0.9 + i * 0.27) + ph)),
                                   b.Y + b.H * (0.5f + 0.42f * (float)Math.Sin(t * (1.13 + i * 0.19) + ph * 1.3)));
            g.RadiusX = b.W * (0.36f + 0.06f * i) * swell; g.RadiusY = b.H * (0.85f + 0.1f * i) * swell;
            g.Opacity = opacity * (0.75f + 0.25f * amp);
            fill(g);
        }
        _dyn.Color = new Color4(0.03f, 0.03f, 0.035f, set.Veil * opacity);
        fill(_dyn);
    }

    // ---------------------------------------------------------------- Phase 6: the AI orb and voice bars

    static readonly uint[] OrbColours = [0xFFFF8A65, 0xFFFFD166, 0xFF6FCF97, 0xFF5AC8D8, 0xFFF28FB0];
    static readonly uint[] OrbAmber = [0xFFFFB340, 0xFFFF8A3D, 0xFFFFD166];
    ID2D1RadialGradientBrush[]? _orb, _orbAmber;
    float _voiceShown;

    ID2D1RadialGradientBrush[] OrbBrushes(ID2D1DeviceContext ctx, uint[] cols)
    {
        var r = new ID2D1RadialGradientBrush[cols.Length];
        for (int i = 0; i < cols.Length; i++)
        {
            using var stops = ctx.CreateGradientStopCollection([
                new GradientStop { Position = 0, Color = C(cols[i], 0.95f) },
                new GradientStop { Position = 0.6f, Color = C(cols[i], 0.45f) },
                new GradientStop { Position = 1, Color = C(cols[i], 0) }]);
            r[i] = ctx.CreateRadialGradientBrush(new RadialGradientBrushProperties(), stops);
        }
        return r;
    }

    /// <summary>
    /// Bolt's colour orb: soft coloured blobs circling inside a disc (the draft's conic gradient, blurred).
    /// Value = spin speed (thinking is slow); it swells a little with the voice level while listening or speaking.
    /// </summary>
    void DrawOrb(ID2D1DeviceContext ctx, Elem e, Box b)
    {
        bool amber = e.Tone == Tone.Amber;
        var brushes = amber ? (_orbAmber ??= OrbBrushes(ctx, OrbAmber)) : (_orb ??= OrbBrushes(ctx, OrbColours));
        float lvl = _voiceShown;
        float R = b.W / 2 * (0.92f + 0.12f * lvl);
        var c = b.Center;
        ctx.FillEllipse(new Ellipse(c, R, R), _brush[Tone.Track]);
        double rot = _clock * 2 * Math.PI / 3.2 * Math.Max(0.1, e.Value);   // the draft: one turn per 3.2 s
        for (int i = 0; i < brushes.Length; i++)
        {
            double a = rot + i * 2 * Math.PI / brushes.Length;
            var bc = new Vector2(c.X + (float)Math.Cos(a) * R * 0.38f, c.Y + (float)Math.Sin(a) * R * 0.38f);
            var br = brushes[i];
            br.Center = bc; br.GradientOriginOffset = Vector2.Zero; br.RadiusX = br.RadiusY = R * 0.66f;
            ctx.FillEllipse(new Ellipse(bc, R * 0.62f, R * 0.62f), br);
        }
    }

    /// <summary>Five bars that follow Bolt's microphone while listening, or its own voice while speaking.</summary>
    void DrawVoiceBars(ID2D1DeviceContext ctx, Elem e, Box b)
    {
        const int n = 5;
        float bw = b.W / (n + (n - 1) * 0.8f), gap = bw * 0.8f;
        for (int i = 0; i < n; i++)
        {
            double wob = 0.55 + 0.45 * Math.Sin(_clock * (8.3 + i * 1.9) + i * 1.3);
            double shape = 1 - Math.Abs(i - (n - 1) / 2.0) / n;   // taller in the middle
            double amp = 0.18 + 0.82 * Math.Clamp(_voiceShown * 1.4, 0, 1) * wob * (0.55 + 0.45 * shape);
            float bh = Math.Max(bw, (float)(b.H * amp));
            float bx = b.X + i * (bw + gap), by = b.Y + (b.H - bh) / 2;
            _dyn.Color = new Color4(1, 1, 1, 0.55f + 0.45f * (float)amp);
            ctx.FillRoundedRectangle(new RoundedRectangle(new System.Drawing.RectangleF(bx, by, bw, bh), bw / 2, bw / 2), _dyn);
        }
    }

    LiquidSet MakeLiquid(ID2D1DeviceContext ctx, int version, uint[] pal)
    {
        var blobs = new List<ID2D1RadialGradientBrush>();
        float maxL = 0;
        foreach (var col in pal.Take(3))
        {
            using var stops = ctx.CreateGradientStopCollection([
                new GradientStop { Position = 0, Color = C(col, 0.85f) },
                new GradientStop { Position = 0.55f, Color = C(col, 0.35f) },
                new GradientStop { Position = 1, Color = C(col, 0) }]);
            blobs.Add(ctx.CreateRadialGradientBrush(new RadialGradientBrushProperties(), stops));
            maxL = Math.Max(maxL, Luminance(col));
        }
        // White text needs a 4.5:1 contrast (WCAG AA): the background under it must stay at or below ~0.18 luminance.
        // A blob centre can reach maxL (plus a beat swell), so the veil darkens it enough for that worst case.
        float worst = Math.Min(1, maxL * 1.1f);
        float veil = worst <= 0.18f ? 0.45f : Math.Clamp((worst - 0.18f) / (worst - 0.012f), 0.45f, 0.85f);
        return new LiquidSet(version, blobs, C(pal[0], 1, 0.22f), veil);
    }

    /// <summary>Relative luminance (sRGB → linear), as used by WCAG contrast.</summary>
    static float Luminance(uint argb)
    {
        static float Lin(uint v) { float c = v / 255f; return c <= 0.04045f ? c / 12.92f : MathF.Pow((c + 0.055f) / 1.055f, 2.4f); }
        return 0.2126f * Lin(argb >> 16 & 0xFF) + 0.7152f * Lin(argb >> 8 & 0xFF) + 0.0722f * Lin(argb & 0xFF);
    }

    /// <summary>Draw an element in its own layout box (callers move it with the context transform).</summary>
    public void Draw(ID2D1DeviceContext ctx, Elem e, Box? at = null)
    {
        var b = at ?? e.Box;
        var brush = _brush[e.Tone];
        switch (e.Kind)
        {
            case ElemKind.Text:
                DrawText(ctx, e.Text, e.Style, e.Tone, b.X, b.Y, b.H);
                break;
            case ElemKind.Dot:
                ctx.FillEllipse(new Ellipse(b.Center, b.W / 2, b.H / 2), brush);
                break;
            case ElemKind.Ring:
                ctx.DrawEllipse(new Ellipse(b.Center, b.W / 2, b.H / 2), brush, 2.4f);
                break;
            case ElemKind.Arc:
            {
                // progress ring: faint full circle, then the remaining part clockwise from the top
                float sw = Math.Max(2.4f, b.W * 0.11f), r = b.W / 2 - sw / 2;
                ctx.DrawEllipse(new Ellipse(b.Center, r, r), _brush[Tone.AmberFill], sw);
                float f = Math.Clamp(e.Value, 0, 1);
                if (f >= 0.999f) ctx.DrawEllipse(new Ellipse(b.Center, r, r), brush, sw);
                else if (f > 0.002f) _icons.Arc(ctx, b.Center, r, -90, -90 + 360 * f, brush, sw);
                break;
            }
            case ElemKind.ChipBg:
                ctx.FillRoundedRectangle(new RoundedRectangle(new System.Drawing.RectangleF(b.X, b.Y, b.W, b.H), b.H / 2, b.H / 2), brush);
                break;
            case ElemKind.Bar:
                ctx.FillRoundedRectangle(new RoundedRectangle(new System.Drawing.RectangleF(b.X, b.Y, Math.Max(b.W, b.H), b.H), b.H / 2, b.H / 2), brush);
                break;
            case ElemKind.Icon:
                _icons.Draw(ctx, e.Icon, b, brush, _brush[Tone.Dim], _brush[e.AccentTone ?? e.Tone], e.Value, e.Flag);
                break;
            case ElemKind.Mark:   // Bolt Watch in the bubble: one icon, with several watches a smaller one and how many
            {
                bool many = e.Text.Length > 0;
                var ib = many ? new Box(b.X - b.W * 0.16f, b.Y + b.H * 0.12f, b.W * 0.76f, b.H * 0.76f) : b;
                _icons.Draw(ctx, e.Icon, ib, brush, _brush[Tone.Dim], brush, e.Value, false);
                if (many) DrawText(ctx, e.Text, e.Style, e.Tone, b.X + b.W * 0.72f, b.Y, b.H);
                break;
            }
            case ElemKind.Art: DrawArt(ctx, e, b); break;
            case ElemKind.Wave: DrawWave(ctx, e, b); break;
            case ElemKind.Progress: DrawProgress(ctx, e, b); break;
            case ElemKind.Liquid: DrawLiquid(ctx, e, b); break;
            case ElemKind.Volume: DrawVolume(ctx, e, b); break;
            case ElemKind.Orb: DrawOrb(ctx, e, b); break;
            case ElemKind.VoiceBars: DrawVoiceBars(ctx, e, b); break;
        }
    }

    public void DrawText(ID2D1DeviceContext ctx, string s, TextStyle style, Tone tone, float x, float y, float h)
    {
        if (string.IsNullOrEmpty(s)) return;
        ctx.DrawText(s, _fmt[style], new Rect(x, y, Measure(style, s) + 8, h), _brush[tone], DrawTextOptions.EnableColorFont);
    }

    public void Dispose()
    {
        foreach (var (bmp, brush) in _art.Values) { brush.Dispose(); bmp.Dispose(); }
        _art.Clear();
        _liqNow?.Dispose(); _liqOld?.Dispose();
        _dyn.Dispose();
        _icons.Dispose();
        foreach (var f in _fmt.Values) f.Dispose();
        foreach (var b in _brush.Values) b.Dispose();
    }
}
