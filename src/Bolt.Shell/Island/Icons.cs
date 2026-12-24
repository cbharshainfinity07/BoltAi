using System.Numerics;
using Vortice.Direct2D1;
using Vortice.Mathematics;

namespace Bolt.Shell.Island;

/// <summary>Glyphs redrawn in the SF Symbols style (no Apple assets), on a 24-unit grid.</summary>
internal enum IconId { None, Battery, Speaker, Sun, Moon, Wifi, Ethernet, Shield, Airplane, Headphones, Bluetooth, Drive, Leaf, Hotspot, Play, Pause, Prev, Next, Music, List, Laptop, Check, Back, Timer, Stopwatch, Close, Plus, Flag, Note, Clipboard, Gauge, Grid, Download, Camera, Calendar, Tray, Message }

internal sealed class Icons : IDisposable
{
    readonly ID2D1Factory _factory;
    readonly ID2D1StrokeStyle _round;
    readonly ID2D1SolidColorBrush _black;

    public Icons(ID2D1DeviceContext ctx)
    {
        _factory = ctx.Factory;
        _round = _factory.CreateStrokeStyle(new StrokeStyleProperties
        {
            StartCap = CapStyle.Round, EndCap = CapStyle.Round, DashCap = CapStyle.Round, LineJoin = LineJoin.Round,
        });
        _black = ctx.CreateSolidColorBrush(new Color4(0, 0, 0, 1));
    }

    /// <param name="value">0–1 level (battery fill, volume waves, Wi-Fi bars)</param>
    /// <param name="flag">charging bolt / muted / Wi-Fi off</param>
    public void Draw(ID2D1DeviceContext ctx, IconId id, Box b, ID2D1Brush fg, ID2D1Brush dim, ID2D1Brush accent, float value, bool flag)
    {
        float s = b.W / 24f;
        Vector2 P(float x, float y) => new(b.X + x * s, b.Y + y * s);
        float sw = 1.7f * s;

        switch (id)
        {
            case IconId.Battery:
            {
                ctx.DrawRoundedRectangle(RR(P(2, 7), P(20.2f, 17), 3.4f * s), dim, 1.3f * s);
                ctx.FillRoundedRectangle(RR(P(21, 10.2f), P(22.4f, 13.8f), 0.7f * s), dim);
                float v = Math.Clamp(value, 0, 1);
                if (v > 0.01f)
                    ctx.FillRoundedRectangle(RR(P(3.7f, 8.7f), P(3.7f + 14.8f * Math.Max(v, 0.12f), 15.3f), 1.9f * s), accent);
                if (flag)   // charging bolt, cut out in black with a white core
                {
                    using var bolt = Poly(true, P(12.6f, 5.6f), P(8.2f, 12.6f), P(11.3f, 12.6f), P(10.4f, 18.4f), P(14.9f, 11.3f), P(11.8f, 11.3f));
                    ctx.DrawGeometry(bolt, _black, 1.6f * s, _round);
                    ctx.FillGeometry(bolt, fg);
                }
                break;
            }
            case IconId.Speaker:
            {
                using var body = Poly(true, P(3, 9.3f), P(7, 9.3f), P(11.6f, 5.2f), P(11.6f, 18.8f), P(7, 14.7f), P(3, 14.7f));
                ctx.FillGeometry(body, fg);
                if (flag)
                {
                    ctx.DrawLine(P(15.2f, 9.2f), P(20.8f, 14.8f), fg, sw, _round);
                    ctx.DrawLine(P(20.8f, 9.2f), P(15.2f, 14.8f), fg, sw, _round);
                }
                else
                {
                    int waves = value <= 0.001f ? 0 : value < 0.34f ? 1 : value < 0.67f ? 2 : 3;
                    float[] radii = [4.2f, 7.4f, 10.6f];
                    for (int i = 0; i < 3; i++)
                        Arc(ctx, P(11.2f, 12), radii[i] * s, -42, 42, i < waves ? fg : dim, sw);
                }
                break;
            }
            case IconId.Sun:
                ctx.FillEllipse(new Ellipse(P(12, 12), 4.3f * s, 4.3f * s), fg);
                for (int i = 0; i < 8; i++)
                {
                    double a = i * Math.PI / 4;
                    var d = new Vector2((float)Math.Cos(a), (float)Math.Sin(a));
                    ctx.DrawLine(P(12, 12) + d * 7f * s, P(12, 12) + d * 9.6f * s, fg, sw, _round);
                }
                break;
            case IconId.Moon:
                ctx.FillEllipse(new Ellipse(P(11.5f, 12.5f), 8.2f * s, 8.2f * s), fg);
                ctx.FillEllipse(new Ellipse(P(16.3f, 8.2f), 7.2f * s, 7.2f * s), _black);   // the island is black
                break;
            case IconId.Wifi:
            {
                int bars = flag ? 0 : Math.Clamp((int)Math.Ceiling(value * 3 - 0.001), 0, 3);
                ctx.FillEllipse(new Ellipse(P(12, 18.6f), 1.8f * s, 1.8f * s), flag ? dim : fg);
                float[] radii = [5.2f, 9.4f, 13.6f];
                for (int i = 0; i < 3; i++)
                    Arc(ctx, P(12, 19.2f), radii[i] * s, -135, -45, i < bars ? fg : dim, 2.0f * s);
                if (flag) ctx.DrawLine(P(4.5f, 3.5f), P(19.5f, 20.5f), fg, sw, _round);
                break;
            }
            case IconId.Ethernet:
                ctx.DrawRoundedRectangle(RR(P(9, 3), P(15, 8.5f), 1.2f * s), fg, 1.5f * s);
                ctx.DrawRoundedRectangle(RR(P(3, 15.5f), P(9, 21), 1.2f * s), fg, 1.5f * s);
                ctx.DrawRoundedRectangle(RR(P(15, 15.5f), P(21, 21), 1.2f * s), fg, 1.5f * s);
                ctx.DrawLine(P(12, 8.5f), P(12, 12), fg, 1.5f * s, _round);
                ctx.DrawLine(P(6, 12), P(18, 12), fg, 1.5f * s, _round);
                ctx.DrawLine(P(6, 12), P(6, 15.5f), fg, 1.5f * s, _round);
                ctx.DrawLine(P(18, 12), P(18, 15.5f), fg, 1.5f * s, _round);
                break;
            case IconId.Shield:
            {
                using var shield = PathOf(sink =>
                {
                    sink.BeginFigure(P(12, 2.6f), FigureBegin.Filled);
                    sink.AddLine(P(19.4f, 5.6f));
                    sink.AddLine(P(19.4f, 11.4f));
                    sink.AddBezier(new BezierSegment { Point1 = P(19.4f, 16.2f), Point2 = P(16.2f, 19.6f), Point3 = P(12, 21.4f) });
                    sink.AddBezier(new BezierSegment { Point1 = P(7.8f, 19.6f), Point2 = P(4.6f, 16.2f), Point3 = P(4.6f, 11.4f) });
                    sink.AddLine(P(4.6f, 5.6f));
                    sink.EndFigure(FigureEnd.Closed);
                });
                ctx.FillGeometry(shield, flag ? accent : dim);
                if (flag)
                {
                    using var tick = Poly(false, P(8.8f, 12), P(11.2f, 14.4f), P(15.4f, 9.6f));
                    ctx.DrawGeometry(tick, _black, 1.9f * s, _round);
                }
                break;
            }
            case IconId.Airplane:
            {
                using var plane = Poly(true, P(12, 2.2f), P(13.4f, 3.8f), P(13.4f, 9.3f), P(21.2f, 13.8f), P(21.2f, 15.8f), P(13.4f, 13.5f),
                    P(13.4f, 18.1f), P(15.8f, 19.9f), P(15.8f, 21.4f), P(12, 20.4f), P(8.2f, 21.4f), P(8.2f, 19.9f),
                    P(10.6f, 18.1f), P(10.6f, 13.5f), P(2.8f, 15.8f), P(2.8f, 13.8f), P(10.6f, 9.3f), P(10.6f, 3.8f));
                ctx.FillGeometry(plane, flag ? accent : fg);
                break;
            }
            case IconId.Headphones:
                Arc(ctx, P(12, 13.5f), 8.3f * s, -180, 0, fg, 2.0f * s);
                ctx.FillRoundedRectangle(RR(P(2.6f, 12.6f), P(7.4f, 20.6f), 2.2f * s), fg);
                ctx.FillRoundedRectangle(RR(P(16.6f, 12.6f), P(21.4f, 20.6f), 2.2f * s), fg);
                break;
            case IconId.Bluetooth:
            {
                using var rune = Poly(false, P(7, 7.6f), P(17, 16.4f), P(12, 21), P(12, 3), P(17, 7.6f), P(7, 16.4f));
                ctx.DrawGeometry(rune, fg, 1.9f * s, _round);
                break;
            }
            case IconId.Drive:
                ctx.DrawRoundedRectangle(RR(P(2.5f, 7), P(21.5f, 17), 2.6f * s), fg, 1.6f * s);
                ctx.FillEllipse(new Ellipse(P(17.6f, 12), 1.2f * s, 1.2f * s), accent);
                ctx.DrawLine(P(6, 12), P(12.5f, 12), fg, 1.6f * s, _round);
                break;
            case IconId.Hotspot:
                // broadcast glyph: centre dot with two arcs on each side
                ctx.FillEllipse(new Ellipse(P(12, 12), 2.3f * s, 2.3f * s), fg);
                Arc(ctx, P(12, 12), 5.6f * s, -40, 40, fg, sw);
                Arc(ctx, P(12, 12), 5.6f * s, 140, 220, fg, sw);
                Arc(ctx, P(12, 12), 9.4f * s, -40, 40, fg, sw);
                Arc(ctx, P(12, 12), 9.4f * s, 140, 220, fg, sw);
                break;
            case IconId.Play:
            {
                using var tri = Poly(true, P(6.5f, 3.6f), P(20.6f, 12), P(6.5f, 20.4f));
                ctx.DrawGeometry(tri, fg, 2.2f * s, _round);   // rounded corners
                ctx.FillGeometry(tri, fg);
                break;
            }
            case IconId.Pause:
                ctx.FillRoundedRectangle(RR(P(5.2f, 3.6f), P(10, 20.4f), 1.6f * s), fg);
                ctx.FillRoundedRectangle(RR(P(14, 3.6f), P(18.8f, 20.4f), 1.6f * s), fg);
                break;
            case IconId.Prev:
            case IconId.Next:
            {
                // two joined triangles (SF "backward.fill" / "forward.fill")
                bool next = id == IconId.Next;
                Vector2 Q(float x, float y) => next ? P(x, y) : P(24 - x, y);
                using var a = Poly(true, Q(2.6f, 6.2f), Q(12, 12), Q(2.6f, 17.8f));
                using var b2 = Poly(true, Q(12, 6.2f), Q(21.4f, 12), Q(12, 17.8f));
                foreach (var g in new[] { a, b2 }) { ctx.DrawGeometry(g, fg, 1.6f * s, _round); ctx.FillGeometry(g, fg); }
                break;
            }
            case IconId.Music:
                ctx.FillEllipse(new Ellipse(P(7.6f, 17.6f), 3.3f * s, 2.8f * s), fg);
                ctx.FillEllipse(new Ellipse(P(17.6f, 15.6f), 3.3f * s, 2.8f * s), fg);
                ctx.DrawLine(P(10.6f, 17.4f), P(10.6f, 5.4f), fg, 1.8f * s, _round);
                ctx.DrawLine(P(20.6f, 15.4f), P(20.6f, 3.4f), fg, 1.8f * s, _round);
                ctx.DrawLine(P(10.6f, 5.4f), P(20.6f, 3.4f), fg, 2.6f * s, _round);
                break;
            case IconId.List:
                for (int i = 0; i < 3; i++)
                {
                    float yy = 6.5f + i * 5.5f;
                    ctx.FillEllipse(new Ellipse(P(4.5f, yy), 1.3f * s, 1.3f * s), fg);
                    ctx.DrawLine(P(8.5f, yy), P(20, yy), fg, 1.7f * s, _round);
                }
                break;
            case IconId.Laptop:
                ctx.DrawRoundedRectangle(RR(P(4.5f, 5.5f), P(19.5f, 15.5f), 1.6f * s), fg, 1.6f * s);
                ctx.DrawLine(P(2, 18.5f), P(22, 18.5f), fg, 1.8f * s, _round);
                break;
            case IconId.Check:
            {
                using var tick = Poly(false, P(4.5f, 12.5f), P(9.5f, 17.5f), P(19.5f, 6.5f));
                ctx.DrawGeometry(tick, fg, 2.4f * s, _round);
                break;
            }
            case IconId.Download:
                // arrow into a tray (SF "arrow.down.to.line")
                ctx.DrawLine(P(12, 3.5f), P(12, 15), fg, sw, _round);
                ctx.DrawLine(P(7, 10.5f), P(12, 15.5f), fg, sw, _round);
                ctx.DrawLine(P(17, 10.5f), P(12, 15.5f), fg, sw, _round);
                ctx.DrawLine(P(5, 20), P(19, 20), fg, sw, _round);
                break;
            case IconId.Camera:
                // screenshot: viewfinder corners
                foreach (var (cx0, cy0, dx, dy) in new[] { (3f, 3f, 1f, 1f), (21f, 3f, -1f, 1f), (3f, 21f, 1f, -1f), (21f, 21f, -1f, -1f) })
                {
                    ctx.DrawLine(P(cx0, cy0), P(cx0 + 5 * dx, cy0), fg, sw, _round);
                    ctx.DrawLine(P(cx0, cy0), P(cx0, cy0 + 5 * dy), fg, sw, _round);
                }
                ctx.DrawEllipse(new Ellipse(P(12, 12), 3.6f * s, 3.6f * s), fg, sw);
                break;
            case IconId.Calendar:
                ctx.DrawRoundedRectangle(RR(P(3.5f, 5), P(20.5f, 20.5f), 3 * s), fg, sw);
                ctx.DrawLine(P(3.5f, 10), P(20.5f, 10), fg, sw, _round);
                ctx.DrawLine(P(8, 3), P(8, 6.5f), fg, sw, _round);
                ctx.DrawLine(P(16, 3), P(16, 6.5f), fg, sw, _round);
                ctx.FillEllipse(new Ellipse(P(12, 15), 1.5f * s, 1.5f * s), fg);
                break;
            case IconId.Tray:
                // the shelf: an open tray (SF "tray")
                ctx.DrawLine(P(3, 13), P(6.5f, 5), fg, sw, _round);
                ctx.DrawLine(P(21, 13), P(17.5f, 5), fg, sw, _round);
                ctx.DrawLine(P(6.5f, 5), P(17.5f, 5), fg, sw, _round);
                ctx.DrawRoundedRectangle(RR(P(3, 13), P(21, 20), 2 * s), fg, sw);
                ctx.DrawLine(P(3, 13), P(8.5f, 13), fg, sw, _round);
                ctx.DrawLine(P(15.5f, 13), P(21, 13), fg, sw, _round);
                ctx.DrawLine(P(8.5f, 13), P(9.5f, 15.5f), fg, sw, _round);
                ctx.DrawLine(P(15.5f, 13), P(14.5f, 15.5f), fg, sw, _round);
                ctx.DrawLine(P(9.5f, 15.5f), P(14.5f, 15.5f), fg, sw, _round);
                break;
            case IconId.Gauge:
                // a dial with a needle (SF "gauge")
                Arc(ctx, P(12, 14), 9 * s, 160, 380, fg, sw);
                ctx.DrawLine(P(12, 14), P(16.2f, 9.2f), fg, sw, _round);
                ctx.FillEllipse(new Ellipse(P(12, 14), 1.6f * s, 1.6f * s), fg);
                break;
            case IconId.Grid:
                // four rounded squares (SF "square.grid.2x2")
                foreach (var (gx, gy) in new[] { (3.5f, 3.5f), (13.5f, 3.5f), (3.5f, 13.5f), (13.5f, 13.5f) })
                    ctx.DrawRoundedRectangle(RR(P(gx, gy), P(gx + 7, gy + 7), 1.8f * s), fg, sw);
                break;
            case IconId.Note:
                // a page with lines (SF "note.text")
                ctx.DrawRoundedRectangle(RR(P(4.5f, 3), P(19.5f, 21), 2.6f * s), fg, sw);
                ctx.DrawLine(P(8, 8.5f), P(16, 8.5f), fg, sw, _round);
                ctx.DrawLine(P(8, 12.5f), P(16, 12.5f), fg, sw, _round);
                ctx.DrawLine(P(8, 16.5f), P(13, 16.5f), fg, sw, _round);
                break;
            case IconId.Message:
            {
                // a speech bubble with its tail (SF "message")
                ctx.DrawRoundedRectangle(RR(P(3, 4), P(21, 17), 5.5f * s), fg, sw);
                using var tail = Poly(true, P(7, 16.4f), P(12, 16.4f), P(7, 21));
                ctx.FillGeometry(tail, fg);
                break;
            }
            case IconId.Clipboard:
                // a board with its clip on top (SF "doc.on.clipboard")
                ctx.DrawRoundedRectangle(RR(P(4.5f, 4.5f), P(19.5f, 21.5f), 2.6f * s), fg, sw);
                ctx.FillRoundedRectangle(RR(P(8.5f, 2.5f), P(15.5f, 6.5f), 1.4f * s), fg);
                ctx.DrawLine(P(8.5f, 12), P(15.5f, 12), fg, sw, _round);
                ctx.DrawLine(P(8.5f, 16), P(13.5f, 16), fg, sw, _round);
                break;
            case IconId.Timer:
            case IconId.Stopwatch:
            {
                // SF "timer" / "stopwatch": a dial with a hand; the stopwatch has a crown and button on top
                ctx.DrawEllipse(new Ellipse(P(12, 13.2f), 8.2f * s, 8.2f * s), fg, sw);
                ctx.DrawLine(P(12, 13.2f), P(12, 8.6f), fg, sw, _round);
                if (id == IconId.Stopwatch)
                {
                    ctx.DrawLine(P(9.6f, 2.6f), P(14.4f, 2.6f), fg, sw, _round);
                    ctx.DrawLine(P(12, 2.6f), P(12, 5), fg, sw, _round);
                    ctx.DrawLine(P(18.6f, 5.6f), P(20, 4.2f), fg, sw, _round);
                }
                else ctx.DrawLine(P(12, 13.2f), P(15.2f, 15.2f), fg, sw, _round);
                break;
            }
            case IconId.Close:
                ctx.DrawLine(P(6.5f, 6.5f), P(17.5f, 17.5f), fg, 2.2f * s, _round);
                ctx.DrawLine(P(17.5f, 6.5f), P(6.5f, 17.5f), fg, 2.2f * s, _round);
                break;
            case IconId.Plus:
                ctx.DrawLine(P(12, 5), P(12, 19), fg, 2.2f * s, _round);
                ctx.DrawLine(P(5, 12), P(19, 12), fg, 2.2f * s, _round);
                break;
            case IconId.Flag:
            {
                ctx.DrawLine(P(6, 3.5f), P(6, 21), fg, 2 * s, _round);
                using var fl = Poly(true, P(6, 4), P(18.5f, 4), P(15.5f, 8.5f), P(18.5f, 13), P(6, 13));
                ctx.FillGeometry(fl, fg);
                break;
            }
            case IconId.Back:
            {
                using var chev = Poly(false, P(15, 4.5f), P(7.5f, 12), P(15, 19.5f));
                ctx.DrawGeometry(chev, fg, 2.3f * s, _round);
                break;
            }
            case IconId.Leaf:
            {
                using var leaf = PathOf(sink =>
                {
                    sink.BeginFigure(P(4.5f, 19.5f), FigureBegin.Filled);
                    sink.AddBezier(new BezierSegment { Point1 = P(4, 9), Point2 = P(11, 4), Point3 = P(20.5f, 3.5f) });
                    sink.AddBezier(new BezierSegment { Point1 = P(20.5f, 13), Point2 = P(14, 20), Point3 = P(4.5f, 19.5f) });
                    sink.EndFigure(FigureEnd.Closed);
                });
                ctx.FillGeometry(leaf, accent);
                ctx.DrawLine(P(4.5f, 19.5f), P(14, 10), _black, 1.4f * s, _round);
                break;
            }
        }
    }

    static RoundedRectangle RR(Vector2 a, Vector2 b, float r) =>
        new(new System.Drawing.RectangleF(a.X, a.Y, b.X - a.X, b.Y - a.Y), r, r);

    ID2D1PathGeometry Poly(bool closed, params Vector2[] pts) => PathOf(sink =>
    {
        sink.BeginFigure(pts[0], closed ? FigureBegin.Filled : FigureBegin.Hollow);
        for (int i = 1; i < pts.Length; i++) sink.AddLine(pts[i]);
        sink.EndFigure(closed ? FigureEnd.Closed : FigureEnd.Open);
    });

    ID2D1PathGeometry PathOf(Action<ID2D1GeometrySink> build)
    {
        var g = _factory.CreatePathGeometry();
        using var sink = g.Open();
        build(sink);
        sink.Close();
        return g;
    }

    /// <summary>Arc around c from angle a0 to a1 (degrees, 0 = right, clockwise on screen).</summary>
    public void Arc(ID2D1DeviceContext ctx, Vector2 c, float r, float a0, float a1, ID2D1Brush brush, float width)
    {
        Vector2 At(float deg) { double a = deg * Math.PI / 180; return c + new Vector2((float)Math.Cos(a), (float)Math.Sin(a)) * r; }
        using var g = PathOf(sink =>
        {
            sink.BeginFigure(At(a0), FigureBegin.Hollow);
            sink.AddArc(new ArcSegment
            {
                Point = At(a1), Size = new Size(r, r), RotationAngle = 0,
                SweepDirection = SweepDirection.Clockwise, ArcSize = Math.Abs(a1 - a0) > 180 ? ArcSize.Large : ArcSize.Small,
            });
            sink.EndFigure(FigureEnd.Open);
        });
        ctx.DrawGeometry(g, brush, width, _round);
    }

    public void Dispose() { _round.Dispose(); _black.Dispose(); }
}
