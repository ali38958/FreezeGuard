using System.Collections.Concurrent;
using System.Drawing;
using System.Drawing.Drawing2D;

namespace FreezeGuard.App.UI;

internal enum AppGlyph
{
    BrandShieldSnowflake,
    Pulse,
    ShieldCheck,
    HangMedical,
    Gear,
    HistoryClock,
    TestFlask,
    CpuChip,
    RamModule,
    Stopwatch,
    ProcessList,
    BarChart,
    Search,
    Bolt,
    Minimize,
    ExitDoor,
    RestoreUndo,
    Info,
    Star,
    ShieldSolid
}

/// <summary>
/// Crisp GDI+ anti-aliased vector icon renderer (zero external asset files required).
/// </summary>
internal static class VectorIcons
{
    public static void DrawBrandLogo(Graphics g, Rectangle bounds)
    {
        g.SmoothingMode = SmoothingMode.AntiAlias;
        float x = bounds.X, y = bounds.Y, w = bounds.Width, h = bounds.Height;

        PointF[] shield =
        [
            new(x + w * 0.50f, y + h * 0.05f),
            new(x + w * 0.90f, y + h * 0.18f),
            new(x + w * 0.87f, y + h * 0.56f),
            new(x + w * 0.50f, y + h * 0.95f),
            new(x + w * 0.13f, y + h * 0.56f),
            new(x + w * 0.10f, y + h * 0.18f)
        ];

        using var grad = new LinearGradientBrush(bounds, Color.FromArgb(40, 130, 246), Color.FromArgb(24, 58, 128), LinearGradientMode.Vertical);
        using var rim = new Pen(Color.FromArgb(110, 195, 255), 1.6f);
        g.FillPolygon(grad, shield);
        g.DrawPolygon(rim, shield);

        // Crisp 6-point snowflake inside the shield
        float cx = x + w * 0.50f;
        float cy = y + h * 0.49f;
        float r = w * 0.24f;
        using var snowPen = new Pen(Color.FromArgb(224, 247, 255), 1.6f)
        {
            StartCap = LineCap.Round,
            EndCap = LineCap.Round
        };

        for (int i = 0; i < 6; i++)
        {
            double ang = i * Math.PI / 3.0;
            float dx = (float)Math.Cos(ang);
            float dy = (float)Math.Sin(ang);
            g.DrawLine(snowPen, cx, cy, cx + dx * r, cy + dy * r);

            // Tiny crystal branches
            float bx = cx + dx * (r * 0.62f);
            float by = cy + dy * (r * 0.62f);
            float br = r * 0.28f;
            double a1 = ang + 0.65;
            double a2 = ang - 0.65;
            g.DrawLine(snowPen, bx, by, bx + (float)Math.Cos(a1) * br, by + (float)Math.Sin(a1) * br);
            g.DrawLine(snowPen, bx, by, bx + (float)Math.Cos(a2) * br, by + (float)Math.Sin(a2) * br);
        }
    }

    public static void DrawGlyph(Graphics g, AppGlyph glyph, RectangleF rect, Color color, float strokeWidth = 1.6f)
    {
        g.SmoothingMode = SmoothingMode.AntiAlias;
        using var pen = new Pen(color, strokeWidth)
        {
            StartCap = LineCap.Round,
            EndCap = LineCap.Round,
            LineJoin = LineJoin.Round
        };
        using var brush = new SolidBrush(color);

        float x = rect.X, y = rect.Y, w = rect.Width, h = rect.Height;
        float cx = x + w * 0.5f, cy = y + h * 0.5f;

        switch (glyph)
        {
            case AppGlyph.Pulse:
                g.DrawLines(pen,
                [
                    new PointF(x + w * 0.08f, cy),
                    new PointF(x + w * 0.28f, cy),
                    new PointF(x + w * 0.40f, y + h * 0.16f),
                    new PointF(x + w * 0.56f, y + h * 0.84f),
                    new PointF(x + w * 0.68f, cy),
                    new PointF(x + w * 0.92f, cy)
                ]);
                break;

            case AppGlyph.ShieldCheck:
            case AppGlyph.ShieldSolid:
            {
                PointF[] pts =
                [
                    new(cx, y + h * 0.08f),
                    new(x + w * 0.86f, y + h * 0.22f),
                    new(x + w * 0.82f, y + h * 0.58f),
                    new(cx, y + h * 0.92f),
                    new(x + w * 0.18f, y + h * 0.58f),
                    new(x + w * 0.14f, y + h * 0.22f)
                ];
                if (glyph == AppGlyph.ShieldSolid)
                {
                    g.FillPolygon(brush, pts);
                }
                else
                {
                    g.DrawPolygon(pen, pts);
                    g.DrawLines(pen,
                    [
                        new PointF(x + w * 0.34f, y + h * 0.50f),
                        new PointF(x + w * 0.46f, y + h * 0.63f),
                        new PointF(x + w * 0.68f, y + h * 0.38f)
                    ]);
                }
                break;
            }

            case AppGlyph.HangMedical:
            {
                using var box = DarkTheme.CreateRoundedRect(new Rectangle((int)(x + w * 0.14f), (int)(y + h * 0.14f), (int)(w * 0.72f), (int)(h * 0.72f)), 3);
                g.DrawPath(pen, box);
                g.DrawLine(pen, cx, y + h * 0.32f, cx, y + h * 0.68f);
                g.DrawLine(pen, x + w * 0.32f, cy, x + w * 0.68f, cy);
                break;
            }

            case AppGlyph.Gear:
                g.DrawEllipse(pen, cx - w * 0.22f, cy - h * 0.22f, w * 0.44f, h * 0.44f);
                for (int i = 0; i < 8; i++)
                {
                    double a = i * Math.PI / 4.0;
                    g.DrawLine(pen,
                        cx + (float)Math.Cos(a) * w * 0.27f, cy + (float)Math.Sin(a) * h * 0.27f,
                        cx + (float)Math.Cos(a) * w * 0.42f, cy + (float)Math.Sin(a) * h * 0.42f);
                }
                break;

            case AppGlyph.HistoryClock:
                g.DrawEllipse(pen, x + w * 0.14f, y + h * 0.14f, w * 0.72f, h * 0.72f);
                g.DrawLines(pen,
                [
                    new PointF(cx, y + h * 0.30f),
                    new PointF(cx, cy),
                    new PointF(x + w * 0.68f, y + h * 0.60f)
                ]);
                break;

            case AppGlyph.TestFlask:
                g.DrawLine(pen, x + w * 0.36f, y + h * 0.14f, x + w * 0.64f, y + h * 0.14f);
                g.DrawLines(pen,
                [
                    new PointF(x + w * 0.40f, y + h * 0.14f),
                    new PointF(x + w * 0.40f, y + h * 0.38f),
                    new PointF(x + w * 0.18f, y + h * 0.84f),
                    new PointF(x + w * 0.82f, y + h * 0.84f),
                    new PointF(x + w * 0.60f, y + h * 0.38f),
                    new PointF(x + w * 0.60f, y + h * 0.14f)
                ]);
                break;

            case AppGlyph.CpuChip:
            {
                float m = w * 0.24f;
                g.DrawRectangle(pen, x + m, y + m, w - m * 2, h - m * 2);
                g.DrawRectangle(pen, x + w * 0.37f, y + h * 0.37f, w * 0.26f, h * 0.26f);
                for (int i = 0; i < 3; i++)
                {
                    float frac = 0.34f + i * 0.16f;
                    float px = x + w * frac;
                    float py = y + h * frac;
                    g.DrawLine(pen, px, y + h * 0.12f, px, y + m);
                    g.DrawLine(pen, px, y + h - m, px, y + h * 0.88f);
                    g.DrawLine(pen, x + w * 0.12f, py, x + m, py);
                    g.DrawLine(pen, x + w - m, py, x + w * 0.88f, py);
                }
                break;
            }

            case AppGlyph.RamModule:
                g.DrawRectangle(pen, x + w * 0.12f, y + h * 0.28f, w * 0.76f, h * 0.42f);
                for (int i = 0; i < 3; i++)
                {
                    float rx = x + w * (0.22f + i * 0.22f);
                    g.FillRectangle(brush, rx, y + h * 0.38f, w * 0.12f, h * 0.20f);
                }
                for (int i = 0; i < 4; i++)
                {
                    float px = x + w * (0.20f + i * 0.20f);
                    g.DrawLine(pen, px, y + h * 0.70f, px, y + h * 0.84f);
                }
                break;

            case AppGlyph.Stopwatch:
                g.DrawLine(pen, cx - w * 0.14f, y + h * 0.12f, cx + w * 0.14f, y + h * 0.12f);
                g.DrawEllipse(pen, x + w * 0.16f, y + h * 0.22f, w * 0.68f, h * 0.68f);
                g.DrawLine(pen, cx, y + h * 0.56f, x + w * 0.66f, y + h * 0.40f);
                break;

            case AppGlyph.ProcessList:
                for (int i = 0; i < 3; i++)
                {
                    float ry = y + h * (0.26f + i * 0.24f);
                    g.FillEllipse(brush, x + w * 0.14f, ry - 1.5f, 3.2f, 3.2f);
                    g.DrawLine(pen, x + w * 0.32f, ry, x + w * 0.86f, ry);
                }
                break;

            case AppGlyph.BarChart:
                g.DrawLine(pen, x + w * 0.24f, y + h * 0.82f, x + w * 0.24f, y + h * 0.45f);
                g.DrawLine(pen, cx, y + h * 0.82f, cx, y + h * 0.20f);
                g.DrawLine(pen, x + w * 0.76f, y + h * 0.82f, x + w * 0.76f, y + h * 0.35f);
                break;

            case AppGlyph.Search:
                g.DrawEllipse(pen, x + w * 0.14f, y + h * 0.14f, w * 0.52f, h * 0.52f);
                g.DrawLine(pen, x + w * 0.60f, y + h * 0.60f, x + w * 0.86f, y + h * 0.86f);
                break;

            case AppGlyph.Bolt:
                g.FillPolygon(brush,
                [
                    new PointF(x + w * 0.58f, y + h * 0.08f),
                    new PointF(x + w * 0.22f, y + h * 0.54f),
                    new PointF(x + w * 0.48f, y + h * 0.54f),
                    new PointF(x + w * 0.38f, y + h * 0.92f),
                    new PointF(x + w * 0.78f, y + h * 0.44f),
                    new PointF(x + w * 0.52f, y + h * 0.44f)
                ]);
                break;

            case AppGlyph.Minimize:
                g.DrawLine(pen, x + w * 0.20f, y + h * 0.70f, x + w * 0.80f, y + h * 0.70f);
                break;

            case AppGlyph.ExitDoor:
                g.DrawLines(pen,
                [
                    new PointF(x + w * 0.52f, y + h * 0.16f),
                    new PointF(x + w * 0.18f, y + h * 0.16f),
                    new PointF(x + w * 0.18f, y + h * 0.84f),
                    new PointF(x + w * 0.52f, y + h * 0.84f)
                ]);
                g.DrawLine(pen, x + w * 0.42f, cy, x + w * 0.86f, cy);
                g.DrawLines(pen,
                [
                    new PointF(x + w * 0.70f, y + h * 0.34f),
                    new PointF(x + w * 0.86f, cy),
                    new PointF(x + w * 0.70f, y + h * 0.66f)
                ]);
                break;

            case AppGlyph.RestoreUndo:
                g.DrawArc(pen, x + w * 0.18f, y + h * 0.18f, w * 0.64f, h * 0.64f, -150, 290);
                g.DrawLines(pen,
                [
                    new PointF(x + w * 0.16f, y + h * 0.22f),
                    new PointF(x + w * 0.18f, y + h * 0.44f),
                    new PointF(x + w * 0.38f, y + h * 0.40f)
                ]);
                break;

            case AppGlyph.Info:
                g.DrawEllipse(pen, x + w * 0.14f, y + h * 0.14f, w * 0.72f, h * 0.72f);
                g.FillEllipse(brush, cx - 1f, y + h * 0.30f, 2.2f, 2.2f);
                g.DrawLine(pen, cx, y + h * 0.46f, cx, y + h * 0.70f);
                break;

            case AppGlyph.Star:
            {
                PointF[] star = new PointF[10];
                for (int i = 0; i < 10; i++)
                {
                    double a = -Math.PI / 2 + i * Math.PI / 5;
                    float rad = (i % 2 == 0) ? w * 0.42f : w * 0.18f;
                    star[i] = new PointF(cx + (float)Math.Cos(a) * rad, cy + (float)Math.Sin(a) * rad);
                }
                g.FillPolygon(brush, star);
                break;
            }
        }
    }
}

/// <summary>
/// Thread-safe cache of 16x16 Windows executable icons extracted lazily via Icon.ExtractAssociatedIcon.
/// </summary>
internal static class ProcessIconCache
{
    private static readonly ConcurrentDictionary<string, Bitmap?> Cache = new(StringComparer.OrdinalIgnoreCase);

    public static Bitmap? GetIconBitmap(string executablePath)
    {
        if (string.IsNullOrWhiteSpace(executablePath))
            return null;

        return Cache.GetOrAdd(executablePath, path =>
        {
            try
            {
                if (!File.Exists(path))
                    return null;
                using var ico = Icon.ExtractAssociatedIcon(path);
                if (ico is null)
                    return null;
                using var raw = ico.ToBitmap();
                return new Bitmap(raw, new Size(16, 16));
            }
            catch
            {
                return null;
            }
        });
    }
}
