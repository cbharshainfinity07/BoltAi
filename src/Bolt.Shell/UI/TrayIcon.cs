using System.Drawing;
using System.Drawing.Drawing2D;

namespace Bolt.Shell.UI;

/// <summary>Draws the tray icon at run time: a white pill (the island) — no binary asset needed.</summary>
internal static class TrayIcon
{
    public static Icon Create()
    {
        int size = System.Windows.Forms.SystemInformation.SmallIconSize.Width;
        using var bmp = new Bitmap(size, size);
        using (var g = Graphics.FromImage(bmp))
        {
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.Clear(Color.Transparent);
            float w = size * 0.86f, h = size * 0.36f, x = (size - w) / 2, y = (size - h) / 2;
            using var path = new GraphicsPath();
            path.AddArc(x, y, h, h, 90, 180);
            path.AddArc(x + w - h, y, h, h, 270, 180);
            path.CloseFigure();
            g.FillPath(Brushes.White, path);
        }
        return Icon.FromHandle(bmp.GetHicon());
    }
}
