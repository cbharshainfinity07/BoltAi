using System.Numerics;
using Bolt.Shell.Core;
using Vortice.Direct2D1;
using Vortice.Direct2D1.Effects;

namespace Bolt.Shell.Island;

/// <summary>
/// Apple-style content motion, per element:
/// - enter: blur → sharp, scale up, slight rise, staggered by order (compact items emerge outward from the camera;
///   icons pop in with a small overshoot, like an SF Symbols bounce)
/// - shared elements (same key in old and new state) glide and resize to their new place on a spring
/// - changed text rolls only the characters that changed, like SwiftUI's numericText transition
/// - exit: quick blur-out, shrink and lift
/// </summary>
internal sealed class ContentAnimator : IDisposable
{
    const double EnterDur = 0.36, BounceDur = 0.5, ExitDur = 0.18, RollDur = 0.42, Stagger = 0.035, FirstDelay = 0.03;
    const float MaxBlur = 6f;

    sealed class Live
    {
        public required Elem E;
        public double Age = 10, Delay;            // entrance clock (10 = already in)
        public Spring Glide = new(1);             // 0 → 1 while moving from From to E.Box
        public Box From;
        public string? OldText; public Box OldBox; public double RollAge = 10; public int RollDir = 1;
        public double ExitAge = -1;               // ≥ 0 while leaving
        public Box Drawn;                         // where it was last drawn (for interruptions)
    }

    readonly ContentPainter _painter;
    List<Live> _live = new();
    readonly List<Live> _exiting = new();
    readonly List<(GaussianBlur blur, Opacity op)> _fx = new();
    readonly List<ID2D1CommandList> _frameLists = new();
    readonly Dictionary<Live, ID2D1CommandList> _blurred = new();
    MotionParams _motion = MotionParams.For(MotionPreset.Apple);

    public ContentAnimator(ContentPainter painter) => _painter = painter;

    /// <summary>A transition is running (entrances, exits, glides, text rolls).</summary>
    public bool Transitioning =>
        _exiting.Count > 0 ||
        _live.Any(l => l.Age < l.Delay + Dur(l) || !l.Glide.AtRest(0.002) || l.RollAge < RollDur);

    /// <summary>Something is drawn from the clock (a playing waveform, progress bar or liquid background).</summary>
    public bool Clocked => _live.Any(l => l.E.Flag && l.E.Kind is ElemKind.Wave or ElemKind.Progress or ElemKind.Liquid or ElemKind.Orb or ElemKind.VoiceBars);

    public bool Busy => Transitioning || Clocked;

    static double Dur(Live l) => l.E.Enter == Enter.Bounce ? BounceDur : EnterDur;

    /// <summary>Diff the new layout against what is on screen and start the right transition for each element.</summary>
    public void SetLayout(List<Elem> next, MotionParams motion, bool instant)
    {
        _motion = motion;
        var old = _live.ToDictionary(l => l.E.Key);
        var result = new List<Live>(next.Count);
        bool anyNew = false;
        foreach (var e in next)
        {
            if (old.Remove(e.Key, out var l) && l.E.Kind == e.Kind)
            {
                var here = l.Drawn.W > 0 ? l.Drawn : l.E.Box;
                if (l.E.Text != e.Text && !e.NoRoll)
                {
                    l.OldText = l.E.Text; l.OldBox = here; l.RollAge = instant ? 10 : 0;
                    l.RollDir = Direction(l.E.Text, e.Text);
                }
                else if (l.E.Box != e.Box && !instant)
                {
                    l.From = here; l.Glide.Value = 0; l.Glide.Velocity = 0; l.Glide.Target = 1;
                }
                l.E = e;
                result.Add(l);
            }
            else
            {
                result.Add(new Live { E = e, Age = instant ? 10 : 0, Delay = FirstDelay + e.Order * Stagger, Drawn = e.Box });
                anyNew = true;
            }
        }
        foreach (var gone in old.Values)
        {
            if (instant) continue;
            gone.ExitAge = 0;
            _exiting.Add(gone);
        }
        // when nothing is shared (a different kind of state), let the old content clear a moment before the new arrives
        if (anyNew && result.All(l => l.Age < 1) && _exiting.Count > 0)
            foreach (var l in result) l.Delay += 0.04;
        _live = result;
    }

    static int Direction(string a, string b)
    {
        static double? Num(string s)
        {
            var digits = new string(s.Where(ch => char.IsDigit(ch) || ch == '.').ToArray());
            return double.TryParse(digits, out var v) ? v : null;
        }
        return Num(a) is double x && Num(b) is double y && y < x ? -1 : 1;
    }

    public void Step(double dt)
    {
        double damp = Math.Max(0.86, _motion.Damping);
        foreach (var l in _live)
        {
            l.Age += dt; l.RollAge += dt;
            l.Glide.Step(dt, _motion.Response, damp);
            if (l.Glide.AtRest(0.002)) l.Glide.Snap();
        }
        foreach (var l in _exiting) l.ExitAge += dt;
        _exiting.RemoveAll(l => l.ExitAge >= ExitDur);
    }

    readonly record struct Look(float Alpha, float Blur, Matrix3x2 Transform, Box? DrawAt);

    Look LookOf(Live l, Box? bubbleRing)
    {
        // where the element is now
        Box at = l.E.Box;
        if (l.E.Key.StartsWith("bubble.") && bubbleRing is { } br) at = br;
        else if (!l.Glide.AtRest(0.002)) at = Box.Lerp(l.From, l.E.Box, (float)l.Glide.Value);
        else if (l.RollAge < RollDur) at = Box.Lerp(l.OldBox, l.E.Box, (float)EaseOut3(l.RollAge / RollDur));
        l.Drawn = at;

        // map the layout box onto the current box (glide + resize; uniform for text so glyphs don't distort)
        // Bars and chips are redrawn at their live box so rounded ends never stretch; text and icons are scaled
        // uniformly from their layout box so glyphs don't distort.
        var eb = l.E.Box;
        bool redraw = l.E.Kind is ElemKind.Bar or ElemKind.ChipBg;
        Matrix3x2 t;
        if (redraw) t = Matrix3x2.Identity;
        else
        {
            float k = eb.H > 0 ? at.H / eb.H : 1;
            t = Matrix3x2.CreateTranslation(-eb.Center) * Matrix3x2.CreateScale(k) * Matrix3x2.CreateTranslation(at.Center);
        }

        float alpha = 1, blur = 0, scale = 1, dx = 0, dy = 0;
        if (l.ExitAge >= 0)
        {
            double p = Math.Clamp(l.ExitAge / ExitDur, 0, 1), e = p * p;
            alpha = (float)(1 - p); blur = (float)(MaxBlur * 0.8 * e); scale = (float)(1 - 0.08 * e); dy = (float)(-3 * e);
        }
        else
        {
            double p = Math.Clamp((l.Age - l.Delay) / Dur(l), 0, 1);
            if (p < 1)
            {
                double e = EaseOut4(p);
                alpha = (float)Math.Min(1, e * 1.5);
                blur = (float)(MaxBlur * (1 - e));
                switch (l.E.Enter)
                {
                    case Enter.Bounce: scale = (float)(0.35 + 0.65 * BackOut(p)); blur *= 0.6f; break;
                    case Enter.OutLeft: scale = (float)(0.85 + 0.15 * e); dx = (float)(10 * (1 - e)); break;
                    case Enter.OutRight: scale = (float)(0.85 + 0.15 * e); dx = (float)(-10 * (1 - e)); break;
                    default: scale = (float)(0.9 + 0.1 * e); dy = (float)(5 * (1 - e)); break;
                }
            }
        }
        var c = at.Center;
        t *= Matrix3x2.CreateTranslation(-c) * Matrix3x2.CreateScale(scale) * Matrix3x2.CreateTranslation(c + new Vector2(dx, dy));
        return new Look(alpha, blur, t, redraw ? at : null);
    }

    static double EaseOut3(double t) => 1 - Math.Pow(1 - t, 3);
    static double EaseOut4(double t) => 1 - Math.Pow(1 - t, 4);
    static double BackOut(double t) { const double c1 = 1.5, c3 = c1 + 1; return 1 + c3 * Math.Pow(t - 1, 3) + c1 * Math.Pow(t - 1, 2); }

    /// <summary>
    /// Pre-pass, before the main BeginDraw: record every element that needs blurring into a command list on a
    /// separate recording context, so the main pass can run it through a Gaussian blur.
    /// </summary>
    public void Record(ID2D1DeviceContext rec, Box? bubbleRing)
    {
        _blurred.Clear();
        foreach (var l in _live.Concat(_exiting))
        {
            var look = LookOf(l, bubbleRing);
            if (look.Blur < 0.25f || look.Alpha <= 0.01f || l.RollAge < RollDur) continue;
            var cl = rec.CreateCommandList();
            rec.Target = cl;
            rec.BeginDraw();
            rec.Transform = Matrix3x2.Identity;
            _painter.Draw(rec, l.E, look.DrawAt);
            rec.EndDraw();
            rec.Target = null;
            cl.Close();
            _frameLists.Add(cl);
            _blurred[l] = cl;
        }
    }

    /// <summary>Main pass: draw all content inside the island mask. baseT = press/scale transform of the island.</summary>
    public void Draw(ID2D1DeviceContext ctx, Matrix3x2 baseT, Box? bubbleRing)
    {
        int fx = 0;
        foreach (var l in _exiting.Concat(_live))
        {
            var look = LookOf(l, bubbleRing);
            if (look.Alpha <= 0.01f) continue;
            ctx.Transform = look.Transform * baseT;

            if (_blurred.TryGetValue(l, out var cl))
            {
                if (fx == _fx.Count) _fx.Add((new GaussianBlur(ctx), new Opacity(ctx)));
                var (blur, op) = _fx[fx++];
                blur.SetInput(0, cl, true);
                blur.StandardDeviation = look.Blur;
                op.SetInputEffect(0, blur, true);
                op.Value = look.Alpha;
                using var img = op.Output;
                ctx.DrawImage(img, null, null, InterpolationMode.Linear, CompositeMode.SourceOver);
                continue;
            }

            bool layer = look.Alpha < 0.995f;
            if (layer) PushOpacity(ctx, look.Alpha);
            if (l.E.Kind == ElemKind.Text && l.RollAge < RollDur && l.OldText is not null)
            {
                ctx.Transform = baseT;   // roll positions are computed in absolute coordinates
                DrawRoll(ctx, l, look);
            }
            else _painter.Draw(ctx, l.E, look.DrawAt);
            if (layer) ctx.PopLayer();
        }
        ctx.Transform = baseT;
    }

    /// <summary>Only the changed middle of the string rolls; the shared prefix stays put and the suffix slides.</summary>
    void DrawRoll(ID2D1DeviceContext ctx, Live l, Look look)
    {
        string a = l.OldText!, b = l.E.Text;
        int pre = 0;
        while (pre < a.Length && pre < b.Length && a[pre] == b[pre]) pre++;
        int suf = 0;
        while (suf < a.Length - pre && suf < b.Length - pre && a[^(suf + 1)] == b[^(suf + 1)]) suf++;
        string p = a[..pre], ma = a[pre..^suf], mb = b[pre..^suf], s = b[^suf..];
        if (suf == 0) s = "";

        var st = l.E.Style; var tone = l.E.Tone;
        double e = EaseOut3(Math.Clamp(l.RollAge / RollDur, 0, 1));
        var at = l.Drawn;
        float x0 = at.X, y = at.Y, h = at.H;
        float wp = _painter.Measure(st, p);
        float wma = _painter.Measure(st, ma), wmb = _painter.Measure(st, mb);
        float lift = h * 0.5f * l.RollDir;

        _painter.DrawText(ctx, p, st, tone, x0, y, h);
        PushOpacity(ctx, (float)Math.Pow(1 - e, 1.6));
        _painter.DrawText(ctx, ma, st, tone, x0 + wp, y - lift * (float)e, h);
        ctx.PopLayer();
        PushOpacity(ctx, (float)e);
        _painter.DrawText(ctx, mb, st, tone, x0 + wp, y + lift * (float)(1 - e), h);
        ctx.PopLayer();
        _painter.DrawText(ctx, s, st, tone, x0 + wp + wma + (wmb - wma) * (float)e, y, h);
    }

    static void PushOpacity(ID2D1DeviceContext ctx, float alpha) =>
        ctx.PushLayer(new LayerParameters1
        {
            ContentBounds = new Vortice.Mathematics.Rect(-4096, -4096, 8192, 8192),
            MaskAntialiasMode = AntialiasMode.PerPrimitive,
            MaskTransform = Matrix3x2.Identity,
            Opacity = Math.Clamp(alpha, 0, 1),
        }, null!);

    /// <summary>Call after the main EndDraw: frees this frame's command lists.</summary>
    public void EndFrame()
    {
        foreach (var cl in _frameLists) cl.Dispose();
        _frameLists.Clear();
        _blurred.Clear();
    }

    public void Dispose()
    {
        EndFrame();
        foreach (var (blur, op) in _fx) { blur.Dispose(); op.Dispose(); }
        _fx.Clear();
    }
}
