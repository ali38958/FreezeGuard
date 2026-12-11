using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;

namespace FreezeGuard.App.UI;

/// <summary>
/// Rounded dark/light glassmorphic container card with crisp vector header, subtitle, and optional header right-slot.
/// </summary>
internal sealed class GlassCardPanel : Panel
{
    public AppGlyph? HeaderGlyph { get; set; }
    public string HeaderTitle { get; set; } = string.Empty;
    public string? HeaderSubtitle { get; set; }
    public Color? HeaderAccent { get; set; }
    public Panel BodyPanel { get; }
    public FlowLayoutPanel HeaderRightFlow { get; }
    public int CornerRadius { get; set; } = 12;

    public GlassCardPanel(string title, AppGlyph? glyph = null, string? subtitle = null, Color? accent = null)
    {
        HeaderTitle = title;
        HeaderGlyph = glyph;
        HeaderSubtitle = subtitle;
        HeaderAccent = accent;

        SetStyle(
            ControlStyles.AllPaintingInWmPaint |
            ControlStyles.UserPaint |
            ControlStyles.OptimizedDoubleBuffer |
            ControlStyles.ResizeRedraw,
            true);

        Dock = DockStyle.Fill;
        Margin = new Padding(6);
        Padding = new Padding(14, 48, 14, 12);
        BackColor = Color.Transparent;

        HeaderRightFlow = new FlowLayoutPanel
        {
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            FlowDirection = FlowDirection.LeftToRight,
            WrapContents = false,
            BackColor = Color.Transparent,
            Size = new Size(0, 28),
            MinimumSize = Size.Empty,
            MaximumSize = Size.Empty,
            Margin = Padding.Empty,
            Padding = Padding.Empty,
            Anchor = AnchorStyles.Top | AnchorStyles.Left,
            Location = new Point(Math.Max(160, Width - 260), 7)
        };

        BodyPanel = new Panel
        {
            Dock = DockStyle.Fill,
            BackColor = DarkTheme.BgCard,
            Padding = new Padding(0, 4, 0, 0)
        };

        Controls.Add(BodyPanel);
        Controls.Add(HeaderRightFlow);

        Resize += (_, _) => RepositionRightSlot();
        Layout += (_, _) => RepositionRightSlot();
        HeaderRightFlow.SizeChanged += (_, _) => RepositionRightSlot();
    }

    private void RepositionRightSlot()
    {
        if (HeaderRightFlow.Controls.Count == 0)
        {
            HeaderRightFlow.Visible = false;
            return;
        }
        HeaderRightFlow.Visible = true;
        int headerHeight = Math.Max(42, HeaderRightFlow.Height + 12);
        int y = Math.Max(5, (headerHeight - HeaderRightFlow.Height) / 2);
        HeaderRightFlow.Location = new Point(Math.Max(160, Width - HeaderRightFlow.Width - 14), y);
        int requiredTop = headerHeight + 5;
        if (Padding.Top != requiredTop)
            Padding = new Padding(14, requiredTop, 14, 12);
    }

    public void RefreshTheme()
    {
        BodyPanel.BackColor = DarkTheme.BgCard;
        Invalidate();
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;

        var rect = new Rectangle(1, 1, Width - 3, Height - 3);
        if (rect.Width < 12 || rect.Height < 12) return;

        using var path = DarkTheme.CreateRoundedRect(rect, CornerRadius);
        using var fill = new LinearGradientBrush(
            rect,
            DarkTheme.BgCard,
            DarkTheme.BlendColor(DarkTheme.BgCard, DarkTheme.BgSidebar, 0.35),
            LinearGradientMode.Vertical);
        using var border = new Pen(DarkTheme.BorderSubtle, 1f);

        g.FillPath(fill, path);
        g.DrawPath(border, path);

        // Subtle divider line below card header
        int divY = Math.Max(rect.Y + 42, Padding.Top - 5);
        using var divPen = new Pen(DarkTheme.GridLine, 1f);
        g.DrawLine(divPen, rect.X + 12, divY, rect.Right - 12, divY);

        int textX = rect.X + 14;
        if (HeaderGlyph.HasValue)
        {
            Color iconColor = HeaderAccent ?? DarkTheme.SkyCyan;
            VectorIcons.DrawGlyph(g, HeaderGlyph.Value, new RectangleF(textX, rect.Y + 13, 17, 17), iconColor, 1.7f);
            textX += 24;
        }

        if (!string.IsNullOrEmpty(HeaderTitle))
        {
            int rightLimit = HeaderRightFlow.Visible ? HeaderRightFlow.Left - 10 : rect.Right - 14;
            int availTitle = Math.Max(60, rightLimit - textX);
            var titleRect = new Rectangle(textX, rect.Y + 12, availTitle, 22);
            TextRenderer.DrawText(
                g,
                HeaderTitle,
                DarkTheme.FontSection,
                titleRect,
                DarkTheme.TextPrimary,
                TextFormatFlags.NoPrefix | TextFormatFlags.EndEllipsis);

            if (!string.IsNullOrEmpty(HeaderSubtitle))
            {
                var sz = TextRenderer.MeasureText(HeaderTitle, DarkTheme.FontSection, Size.Empty, TextFormatFlags.NoPrefix);
                int subX = textX + sz.Width + 4;
                int availSub = rightLimit - subX;
                if (availSub > 36)
                {
                    TextRenderer.DrawText(
                        g,
                        HeaderSubtitle,
                        DarkTheme.FontSmall,
                        new Rectangle(subX, rect.Y + 14, availSub, 18),
                        DarkTheme.TextMuted,
                        TextFormatFlags.NoPrefix | TextFormatFlags.EndEllipsis);
                }
            }
        }
    }
}

/// <summary>
/// Custom-painted rounded pill button supporting gradient fills, glowing borders, and crisp vector glyphs.
/// </summary>
internal sealed class PillButton : Control
{
    private bool _hovered;
    private bool _pressed;

    public Color FillTop { get; set; } = DarkTheme.BgCardElevated;
    public Color FillBottom { get; set; } = DarkTheme.BgCardElevated;
    public Color BorderColor { get; set; } = DarkTheme.BorderSubtle;
    public Color TextColor { get; set; } = Color.White;
    public AppGlyph? Glyph { get; set; }
    public Color? GlyphColor { get; set; }
    public int CornerRadius { get; set; } = 9;
    public bool IsLeftAligned { get; set; }
    public bool IsActiveNav { get; set; }

    public PillButton(string text, int width = 140, int height = 34)
    {
        Text = text;
        Size = new Size(width, height);
        Cursor = Cursors.Hand;
        Font = DarkTheme.FontBodyBold;
        TabStop = true;

        SetStyle(
            ControlStyles.AllPaintingInWmPaint |
            ControlStyles.UserPaint |
            ControlStyles.OptimizedDoubleBuffer |
            ControlStyles.ResizeRedraw |
            ControlStyles.SupportsTransparentBackColor,
            true);
        BackColor = Color.Transparent;
    }

    public void SetSolidStyle(Color fill, Color? border = null, Color? textColor = null)
    {
        FillTop = fill;
        FillBottom = DarkTheme.BlendColor(fill, Color.Black, 0.14);
        BorderColor = border ?? DarkTheme.BlendColor(fill, Color.White, 0.22);
        TextColor = textColor ?? Color.White;
        Invalidate();
    }

    public void SetGradientStyle(Color top, Color bottom, Color border, Color? textColor = null)
    {
        FillTop = top;
        FillBottom = bottom;
        BorderColor = border;
        TextColor = textColor ?? Color.White;
        Invalidate();
    }

    protected override void OnMouseEnter(EventArgs e) { _hovered = true; Invalidate(); base.OnMouseEnter(e); }
    protected override void OnMouseLeave(EventArgs e) { _hovered = false; _pressed = false; Invalidate(); base.OnMouseLeave(e); }
    protected override void OnMouseDown(MouseEventArgs e) { if (e.Button == MouseButtons.Left) { _pressed = true; Invalidate(); } base.OnMouseDown(e); }
    protected override void OnMouseUp(MouseEventArgs e) { _pressed = false; Invalidate(); base.OnMouseUp(e); }
    protected override void OnKeyDown(KeyEventArgs e)
    {
        if (e.KeyCode is Keys.Space or Keys.Enter)
        {
            OnClick(EventArgs.Empty);
            e.Handled = true;
        }
        base.OnKeyDown(e);
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;

        var rect = new Rectangle(1, 1, Width - 3, Height - 3);
        if (rect.Width < 8 || rect.Height < 8) return;

        Color top = FillTop;
        Color bot = FillBottom;
        if (!Enabled)
        {
            top = DarkTheme.BlendColor(top, DarkTheme.BgCanvas, 0.55);
            bot = DarkTheme.BlendColor(bot, DarkTheme.BgCanvas, 0.55);
        }
        else if (_pressed)
        {
            top = DarkTheme.BlendColor(top, Color.Black, 0.18);
            bot = DarkTheme.BlendColor(bot, Color.Black, 0.18);
        }
        else if (_hovered)
        {
            top = DarkTheme.BlendColor(top, Color.White, 0.12);
            bot = DarkTheme.BlendColor(bot, Color.White, 0.08);
        }

        int rad = Math.Min(CornerRadius, rect.Height / 2);
        using var path = DarkTheme.CreateRoundedRect(rect, rad);
        using var brush = new LinearGradientBrush(rect, top, bot, LinearGradientMode.Horizontal);
        using var pen = new Pen(IsActiveNav ? Color.FromArgb(140, 200, 255) : BorderColor, 1.1f);

        g.FillPath(brush, path);
        g.DrawPath(pen, path);

        Color fg = Enabled ? TextColor : DarkTheme.TextMuted;
        if (IsLeftAligned)
        {
            int x = rect.X + 14;
            if (Glyph.HasValue)
            {
                VectorIcons.DrawGlyph(g, Glyph.Value, new RectangleF(x, rect.Y + (rect.Height - 16) / 2f, 16, 16), GlyphColor ?? fg, 1.65f);
                x += 24;
            }
            TextRenderer.DrawText(
                g,
                Text.Trim(),
                Font,
                new Rectangle(x, rect.Y, rect.Right - x - 8, rect.Height),
                fg,
                TextFormatFlags.VerticalCenter | TextFormatFlags.Left | TextFormatFlags.NoPrefix | TextFormatFlags.EndEllipsis);
        }
        else
        {
            if (Glyph.HasValue)
            {
                var txtSz = TextRenderer.MeasureText(Text, Font, Size, TextFormatFlags.NoPrefix);
                int totalW = 16 + 6 + txtSz.Width;
                int startX = rect.X + Math.Max(6, (rect.Width - totalW) / 2);
                VectorIcons.DrawGlyph(g, Glyph.Value, new RectangleF(startX, rect.Y + (rect.Height - 15) / 2f, 15, 15), GlyphColor ?? fg, 1.6f);
                TextRenderer.DrawText(
                    g,
                    Text,
                    Font,
                    new Rectangle(startX + 20, rect.Y, rect.Right - startX - 24, rect.Height),
                    fg,
                    TextFormatFlags.VerticalCenter | TextFormatFlags.Left | TextFormatFlags.NoPrefix | TextFormatFlags.EndEllipsis);
            }
            else
            {
                TextRenderer.DrawText(
                    g,
                    Text,
                    Font,
                    rect,
                    fg,
                    TextFormatFlags.VerticalCenter | TextFormatFlags.HorizontalCenter | TextFormatFlags.NoPrefix | TextFormatFlags.EndEllipsis);
            }
        }
    }
}

/// <summary>
/// Rounded translucent status pill with glowing indicator dot.
/// </summary>
internal sealed class PillBadgeLabel : Control
{
    public Color AccentColor { get; set; } = DarkTheme.Emerald;
    public Color? OverrideFill { get; set; }
    public bool ShowDot { get; set; } = true;

    public PillBadgeLabel(string text, int width = 180, int height = 30)
    {
        Text = text;
        Size = new Size(width, height);
        Font = DarkTheme.FontBodyBold;
        SetStyle(
            ControlStyles.AllPaintingInWmPaint |
            ControlStyles.UserPaint |
            ControlStyles.OptimizedDoubleBuffer |
            ControlStyles.ResizeRedraw |
            ControlStyles.SupportsTransparentBackColor,
            true);
        BackColor = Color.Transparent;
    }

    public void UpdateBadge(string text, Color accent, bool showDot = true, Color? customFill = null)
    {
        Text = text;
        AccentColor = accent;
        ShowDot = showDot;
        OverrideFill = customFill;
        Invalidate();
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;

        var rect = new Rectangle(1, 1, Width - 3, Height - 3);
        if (rect.Width < 10 || rect.Height < 10) return;

        Color fillBg = OverrideFill ?? DarkTheme.BlendColor(DarkTheme.BgHeader, AccentColor, DarkTheme.IsLight ? 0.14 : 0.18);
        Color rimColor = DarkTheme.BlendColor(DarkTheme.BorderSubtle, AccentColor, 0.45);

        using var path = DarkTheme.CreateRoundedRect(rect, rect.Height / 2);
        using var bgBrush = new SolidBrush(fillBg);
        using var rimPen = new Pen(rimColor, 1f);
        g.FillPath(bgBrush, path);
        g.DrawPath(rimPen, path);

        int textLeft = rect.X + 12;
        if (ShowDot)
        {
            float cy = rect.Y + rect.Height / 2f;
            using var glowBrush = new SolidBrush(Color.FromArgb(80, AccentColor));
            using var dotBrush = new SolidBrush(AccentColor);
            g.FillEllipse(glowBrush, textLeft - 2, cy - 6, 12, 12);
            g.FillEllipse(dotBrush, textLeft + 1, cy - 3.5f, 7, 7);
            textLeft += 15;
        }

        TextRenderer.DrawText(
            g,
            Text,
            Font,
            new Rectangle(textLeft, rect.Y, rect.Right - textLeft - 10, rect.Height),
            ShowDot ? AccentColor : DarkTheme.TextPrimary,
            (ShowDot ? TextFormatFlags.Left : TextFormatFlags.HorizontalCenter) | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix | TextFormatFlags.EndEllipsis);
    }
}

/// <summary>
/// Rounded search bar with magnifying-glass vector icon for live filtering.
/// </summary>
internal sealed class SearchBoxControl : Control
{
    public TextBox InnerBox { get; }
    private readonly Label _lblPlaceholder;

    public SearchBoxControl(string placeholder, int width = 205, int height = 30)
    {
        Size = new Size(width, height);
        SetStyle(
            ControlStyles.AllPaintingInWmPaint |
            ControlStyles.UserPaint |
            ControlStyles.OptimizedDoubleBuffer |
            ControlStyles.ResizeRedraw |
            ControlStyles.SupportsTransparentBackColor,
            true);
        BackColor = Color.Transparent;

        InnerBox = new TextBox
        {
            BorderStyle = BorderStyle.None,
            BackColor = DarkTheme.BgInput,
            ForeColor = DarkTheme.TextPrimary,
            Font = DarkTheme.FontSmall,
            Location = new Point(30, 7),
            Width = width - 40,
            Visible = false,
            Anchor = AnchorStyles.Left | AnchorStyles.Right | AnchorStyles.Top
        };

        _lblPlaceholder = new Label
        {
            Text = placeholder,
            Font = DarkTheme.FontSmall,
            ForeColor = DarkTheme.TextMuted,
            BackColor = DarkTheme.BgInput,
            AutoSize = false,
            Location = new Point(30, 6),
            Size = new Size(width - 40, height - 12),
            TextAlign = ContentAlignment.MiddleLeft,
            Cursor = Cursors.IBeam
        };

        void ActivateInput()
        {
            _lblPlaceholder.Visible = false;
            InnerBox.Visible = true;
            InnerBox.Focus();
        }

        _lblPlaceholder.Click += (_, _) => ActivateInput();
        Click += (_, _) => ActivateInput();
        InnerBox.Leave += (_, _) =>
        {
            if (string.IsNullOrEmpty(InnerBox.Text))
            {
                InnerBox.Visible = false;
                _lblPlaceholder.Visible = true;
            }
        };
        InnerBox.TextChanged += (_, _) =>
        {
            bool empty = string.IsNullOrEmpty(InnerBox.Text);
            if (!empty)
            {
                InnerBox.Visible = true;
                _lblPlaceholder.Visible = false;
            }
        };

        Controls.Add(InnerBox);
        Controls.Add(_lblPlaceholder);
        _lblPlaceholder.BringToFront();
    }

    public void RefreshTheme()
    {
        InnerBox.BackColor = DarkTheme.BgInput;
        InnerBox.ForeColor = DarkTheme.TextPrimary;
        _lblPlaceholder.BackColor = DarkTheme.BgInput;
        _lblPlaceholder.ForeColor = DarkTheme.TextMuted;
        Invalidate();
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        var rect = new Rectangle(0, 0, Width - 1, Height - 1);
        using var path = DarkTheme.CreateRoundedRect(rect, 8);
        using var bg = new SolidBrush(DarkTheme.BgInput);
        using var pen = new Pen(DarkTheme.BorderSubtle, 1f);
        g.FillPath(bg, path);
        g.DrawPath(pen, path);

        VectorIcons.DrawGlyph(g, AppGlyph.Search, new RectangleF(10, (Height - 13) / 2f, 13, 13), DarkTheme.TextMuted, 1.5f);
    }
}
