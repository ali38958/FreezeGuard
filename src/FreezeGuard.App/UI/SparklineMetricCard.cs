using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;

namespace FreezeGuard.App.UI;

/// <summary>
/// Glowing glassmorphic telemetry card with frosted vector icon badge, bold primary metric,
/// subtitle, and full-width antialiased bottom sparkline.
/// </summary>
internal sealed class SparklineMetricCard : Control
{
    private readonly Queue<double> _samples = new(64);
    private const int MaxSamples = 60;

    public string MetricTitle { get; set; } = "METRIC";
    public string PrimaryValueText { get; set; } = "0.0%";
    public string SubtitleText { get; set; } = string.Empty;
    public Color AccentColor { get; set; } = DarkTheme.Emerald;
    public Color CardTintColor { get; set; } = DarkTheme.BlueGlow;
    public AppGlyph CardGlyph { get; set; } = AppGlyph.CpuChip;
    public double MaxScaleValue { get; set; } = 100.0;
    public double? ThresholdLineValue { get; set; }
    public bool AutoScaleMax { get; set; }

    public SparklineMetricCard()
    {
        SetStyle(
            ControlStyles.AllPaintingInWmPaint |
            ControlStyles.UserPaint |
            ControlStyles.OptimizedDoubleBuffer |
            ControlStyles.ResizeRedraw |
            ControlStyles.SupportsTransparentBackColor,
            true);
        BackColor = Color.Transparent;
        Height = 132;
        Margin = new Padding(6);
    }

    public void PushSample(double value, string valueText, string subtitle, Color accent)
    {
        if (_samples.Count >= MaxSamples)
            _samples.Dequeue();
        _samples.Enqueue(Math.Max(0.0, value));

        PrimaryValueText = valueText;
        SubtitleText = subtitle;
        AccentColor = accent;

        if (Visible)
            Invalidate();
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;

        var rect = new Rectangle(1, 1, Width - 3, Height - 3);
        if (rect.Width <= 20 || rect.Height <= 20)
            return;

        Color glowAccent = AccentColor;
        Color cardTop = DarkTheme.BlendColor(DarkTheme.BgCard, glowAccent, DarkTheme.IsLight ? 0.05 : 0.08);
        Color cardBot = DarkTheme.BgCard;
        Color borderCol = DarkTheme.BlendColor(DarkTheme.BorderSubtle, glowAccent, DarkTheme.IsLight ? 0.32 : 0.42);

        using var cardPath = DarkTheme.CreateRoundedRect(rect, 12);
        using var cardBrush = new LinearGradientBrush(rect, cardTop, cardBot, LinearGradientMode.Vertical);
        using var borderPen = new Pen(borderCol, 1.1f);
        g.FillPath(cardBrush, cardPath);
        g.DrawPath(borderPen, cardPath);

        // Frosted rounded icon square on the left
        var iconBox = new Rectangle(rect.X + 12, rect.Y + 18, 40, 40);
        using var iconPath = DarkTheme.CreateRoundedRect(iconBox, 10);
        using var iconBg = new SolidBrush(DarkTheme.BlendColor(DarkTheme.BgCard, glowAccent, DarkTheme.IsLight ? 0.14 : 0.20));
        using var iconRim = new Pen(DarkTheme.BlendColor(DarkTheme.BorderSubtle, glowAccent, 0.45), 1f);
        g.FillPath(iconBg, iconPath);
        g.DrawPath(iconRim, iconPath);

        VectorIcons.DrawGlyph(
            g,
            CardGlyph,
            new RectangleF(iconBox.X + 8, iconBox.Y + 8, 24, 24),
            glowAccent,
            1.7f);

        // Title, metric value, subtitle to the right of icon badge
        int textX = iconBox.Right + 10;
        int textW = Math.Max(40, rect.Right - textX - 8);

        TextRenderer.DrawText(
            g,
            MetricTitle,
            DarkTheme.FontSmall,
            new Rectangle(textX, rect.Y + 14, textW, 16),
            DarkTheme.TextSecondary,
            TextFormatFlags.NoPrefix | TextFormatFlags.EndEllipsis);

        Font valueFont = DarkTheme.FontMetricValue;
        var valSize = TextRenderer.MeasureText(PrimaryValueText, valueFont, Size.Empty, TextFormatFlags.NoPrefix);
        Font? tempValFont = null;
        if (valSize.Width > textW)
        {
            tempValFont = new Font("Segoe UI Semibold", 15.0f, FontStyle.Bold);
            valueFont = tempValFont;
        }
        try
        {
            TextRenderer.DrawText(
                g,
                PrimaryValueText,
                valueFont,
                new Rectangle(textX - 1, rect.Y + 30, textW, 30),
                DarkTheme.TextPrimary,
                TextFormatFlags.NoPrefix | TextFormatFlags.EndEllipsis | TextFormatFlags.VerticalCenter);
        }
        finally
        {
            tempValFont?.Dispose();
        }

        TextRenderer.DrawText(
            g,
            SubtitleText,
            DarkTheme.FontSmall,
            new Rectangle(textX, rect.Y + 62, textW, 16),
            DarkTheme.TextMuted,
            TextFormatFlags.NoPrefix | TextFormatFlags.EndEllipsis);

        // Full-width bottom sparkline clipped cleanly inside card radius
        var chartRect = new Rectangle(rect.X + 8, rect.Y + 86, rect.Width - 16, rect.Height - 94);
        if (chartRect.Height < 14 || chartRect.Width < 30 || _samples.Count < 2)
            return;

        var arr = _samples.ToArray();
        double maxScale = MaxScaleValue;
        if (AutoScaleMax)
        {
            double peak = arr.Max();
            if (ThresholdLineValue.HasValue)
                peak = Math.Max(peak, ThresholdLineValue.Value * 1.2);
            maxScale = Math.Max(25.0, peak * 1.15);
        }
        if (maxScale <= 0) maxScale = 100.0;

        if (ThresholdLineValue.HasValue && ThresholdLineValue.Value > 0 && ThresholdLineValue.Value <= maxScale)
        {
            float ty = chartRect.Bottom - (float)(ThresholdLineValue.Value / maxScale * chartRect.Height);
            using var dashPen = new Pen(Color.FromArgb(65, glowAccent), 1f) { DashStyle = DashStyle.Dash };
            g.DrawLine(dashPen, chartRect.Left, ty, chartRect.Right, ty);
        }

        var pts = new PointF[arr.Length];
        float stepX = (float)chartRect.Width / Math.Max(1, MaxSamples - 1);
        int offsetIdx = MaxSamples - arr.Length;

        for (int i = 0; i < arr.Length; i++)
        {
            float x = chartRect.Left + (offsetIdx + i) * stepX;
            double ratio = Math.Clamp(arr[i] / maxScale, 0.0, 1.0);
            float y = chartRect.Bottom - (float)(ratio * chartRect.Height);
            pts[i] = new PointF(x, y);
        }

        using var fillPath = new GraphicsPath();
        fillPath.AddLines(pts);
        fillPath.AddLine(pts[^1].X, chartRect.Bottom, pts[0].X, chartRect.Bottom);
        fillPath.CloseFigure();

        using var gradBrush = new LinearGradientBrush(
            new Rectangle(chartRect.X, chartRect.Y - 2, chartRect.Width, chartRect.Height + 4),
            Color.FromArgb(95, glowAccent),
            Color.FromArgb(4, glowAccent),
            LinearGradientMode.Vertical);
        g.FillPath(gradBrush, fillPath);

        using var glowPen = new Pen(Color.FromArgb(65, glowAccent), 4.0f) { LineJoin = LineJoin.Round };
        using var linePen = new Pen(glowAccent, 1.8f) { LineJoin = LineJoin.Round };
        g.DrawLines(glowPen, pts);
        g.DrawLines(linePen, pts);
    }
}
