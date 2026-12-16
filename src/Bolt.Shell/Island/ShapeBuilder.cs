using System.Numerics;
using Vortice.Direct2D1;

namespace Bolt.Shell.Island;

/// <summary>
/// Squircle-cornered notch / island outline (port of the draft's shapePath).
/// cx: centre x, top: top edge, w/h: size, rb: bottom radius, rt: top radius,
/// s: shoulder (concave flare where a MacBook-style notch meets the screen edge; 0 for the floating island).
/// </summary>
internal static class ShapeBuilder
{
    const float K = 0.4f;

    public static ID2D1PathGeometry Build(ID2D1Factory1 factory, float cx, float top, float w, float h, float rb, float rt, float s)
    {
        float x0 = cx - w / 2, x1 = cx + w / 2, y0 = top, y1 = top + h;
        float ab = Math.Min(Math.Min(rb * 1.28f, w / 2), h);
        float at = Math.Min(Math.Min(rt * 1.28f, w / 2), h);
        if (at + ab > h) { float f = h / (at + ab); at *= f; ab *= f; }

        var geo = factory.CreatePathGeometry();
        using var sink = geo.Open();
        sink.SetFillMode(FillMode.Winding);

        bool shoulders = s > 0.3f;
        if (shoulders)
        {
            sink.BeginFigure(new Vector2(x0 - s, y0), FigureBegin.Filled);
            Bez(sink, x0 - s * .45f, y0, x0, y0 + s * .45f, x0, y0 + s);
        }
        else sink.BeginFigure(new Vector2(x0, y0 + at), FigureBegin.Filled);

        sink.AddLine(new Vector2(x0, y1 - ab));
        Bez(sink, x0, y1 - ab * K, x0 + ab * K, y1, x0 + ab, y1);
        sink.AddLine(new Vector2(x1 - ab, y1));
        Bez(sink, x1 - ab * K, y1, x1, y1 - ab * K, x1, y1 - ab);

        if (shoulders)
        {
            sink.AddLine(new Vector2(x1, y0 + s));
            Bez(sink, x1, y0 + s * .45f, x1 + s * .45f, y0, x1 + s, y0);
        }
        else
        {
            sink.AddLine(new Vector2(x1, y0 + at));
            Bez(sink, x1, y0 + at * K, x1 - at * K, y0, x1 - at, y0);
            sink.AddLine(new Vector2(x0 + at, y0));
            Bez(sink, x0 + at * K, y0, x0, y0 + at * K, x0, y0 + at);
        }
        sink.EndFigure(FigureEnd.Closed);
        sink.Close();
        return geo;
    }

    static void Bez(ID2D1GeometrySink sink, float ax, float ay, float bx, float by, float cx, float cy)
        => sink.AddBezier(new BezierSegment { Point1 = new(ax, ay), Point2 = new(bx, by), Point3 = new(cx, cy) });
}
