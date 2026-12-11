using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;

namespace FreezeGuard.App.UI;

/// <summary>
/// Double-buffered dark telemetry card with live antialiased 60-sample sparkline and optional threshold line.
/// </summary>
internal sealed class SparklineMetricCard : Control
{
    private readonly Queue<double> _samples = new(64);
    private const int MaxSamples = 60;

    public string MetricTitle { get; set; } = "METRIC";
    public string PrimaryValueText { get; set; } = "0.0%";
    public string SubtitleText { get; set; } = string.Empty;
    public Color AccentColor { get; set; } = DarkTheme.Emerald;
    public double MaxScaleValue { get; set; } = 100.0;
    public double? ThresholdLineValue { get; set; }
    public bool AutoScaleMax { get; set; }

    public SparklineMetricCard()
    {
        SetStyle(
            ControlStyles.AllPaintingInWmPaint |
            ControlStyles.UserPaint |
            ControlStyles.OptimizedDoubleBuffer |
            ControlStyles.ResizeRedraw,
            true);
        BackColor = DarkTheme.BgCanvas;
        Height = 122;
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

        if ( Visible )
            Invalidate();
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.Clear(DarkTheme.BgCanvas);

        var rect = new Rectangle(1, 1, Width - 3, Height - 3);
        if (rect.Width <= 10 || rect.Height <= 10)
            return;

        using var cardPath = DarkTheme.CreateRoundedRect(rect, 8);
        using var cardBrush = new SolidBrush(DarkTheme.BgCard);
        using var borderPen = new Pen(DarkTheme.BorderSubtle, 1f);
        g.FillPath(cardBrush, cardPath);
        g.DrawPath(borderPen, cardPath);

        // Left accent bar strip
        using var stripBrush = new SolidBrush(AccentColor);
        g.FillRectangle(stripBrush, new Rectangle(rect.X, rect.Y + 10, 3, 28));

        // Title, primary value, subtitle
        TextRenderer.DrawText(
            g,
            MetricTitle,
            DarkTheme.FontSmall,
            new Point(rect.X + 14, rect.Y + 10),
            DarkTheme.TextSecondary);

        TextRenderer.DrawText(
            g,
            PrimaryValueText,
            DarkTheme.FontMetricValue,
            new Point(rect.X + 12, rect.Y + 26),
            DarkTheme.TextPrimary);

        TextRenderer.DrawText(
            g,
            SubtitleText,
            DarkTheme.FontSmall,
            new Point(rect.X + 14, rect.Y + 62),
            DarkTheme.TextMuted);

        // Sparkline area at bottom
        var chartRect = new Rectangle(rect.X + 12, rect.Y + 80, rect.Width - 24, rect.Height - 90);
        if (chartRect.Height < 14 || chartRect.Width < 20 || _samples.Count < 2)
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

        // Threshold reference dashed line
        if (ThresholdLineValue.HasValue && ThresholdLineValue.Value > 0 && ThresholdLineValue.Value <= maxScale)
        {
            float ty = chartRect.Bottom - (float)(ThresholdLineValue.Value / maxScale * chartRect.Height);
            using var dashPen = new Pen(Color.FromArgb(90, AccentColor), 1f) { DashStyle = DashStyle.Dash };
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
            Color.FromArgb(85, AccentColor),
            Color.FromArgb(8, AccentColor),
            LinearGradientMode.Vertical);
        g.FillPath(gradBrush, fillPath);

        using var linePen = new Pen(AccentColor, 1.8f) { LineJoin = LineJoin.Round };
        g.DrawLines(linePen, pts);
    }
}
