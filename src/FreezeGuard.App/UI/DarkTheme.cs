using System.Drawing;
using System.Drawing.Drawing2D;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Windows.Forms;
using FreezeGuard.Core.Contracts;
using Windows.Win32;
using Windows.Win32.Foundation;
using Windows.Win32.Graphics.Dwm;

namespace FreezeGuard.App.UI;

internal static class DarkTheme
{
    public static bool IsLight { get; private set; }

    // Deep midnight-indigo glassmorphic theme (matches reference mockup)
    public static Color BgCanvas { get; private set; } = Color.FromArgb(10, 16, 32);
    public static Color BgCanvasBottom { get; private set; } = Color.FromArgb(15, 24, 48);
    public static Color BgSidebar { get; private set; } = Color.FromArgb(13, 20, 38);
    public static Color BgHeader { get; private set; } = Color.FromArgb(12, 19, 36);
    public static Color BgCard { get; private set; } = Color.FromArgb(17, 26, 48);
    public static Color BgCardElevated { get; private set; } = Color.FromArgb(26, 39, 70);
    public static Color BgInput { get; private set; } = Color.FromArgb(12, 18, 34);
    public static Color BorderSubtle { get; private set; } = Color.FromArgb(40, 56, 92);

    public static Color TextPrimary { get; private set; } = Color.FromArgb(241, 245, 249);
    public static Color TextSecondary { get; private set; } = Color.FromArgb(160, 178, 208);
    public static Color TextMuted { get; private set; } = Color.FromArgb(110, 130, 162);

    public static Color GridAltRow { get; private set; } = Color.FromArgb(15, 23, 44);
    public static Color GridSelection { get; private set; } = Color.FromArgb(32, 52, 92);
    public static Color GridLine { get; private set; } = Color.FromArgb(29, 42, 70);

    public static Color Emerald => IsLight ? Color.FromArgb(5, 150, 105) : Color.FromArgb(16, 196, 138);
    public static Color Amber => IsLight ? Color.FromArgb(217, 119, 6) : Color.FromArgb(245, 158, 11);
    public static Color CoralRed => IsLight ? Color.FromArgb(220, 38, 38) : Color.FromArgb(239, 68, 68);
    public static Color SkyCyan => IsLight ? Color.FromArgb(2, 132, 199) : Color.FromArgb(56, 189, 248);
    public static Color Indigo => IsLight ? Color.FromArgb(79, 70, 229) : Color.FromArgb(99, 102, 241);
    public static Color BlueGlow => IsLight ? Color.FromArgb(37, 99, 235) : Color.FromArgb(59, 130, 246);
    public static Color SlateGray => Color.FromArgb(100, 116, 139);

    public static readonly Font FontTitle = new("Segoe UI Semibold", 14.5f, FontStyle.Bold);
    public static readonly Font FontSection = new("Segoe UI Semibold", 10.5f, FontStyle.Bold);
    public static readonly Font FontBody = new("Segoe UI", 9.25f, FontStyle.Regular);
    public static readonly Font FontBodyBold = new("Segoe UI Semibold", 9.25f, FontStyle.Bold);
    public static readonly Font FontSmall = new("Segoe UI", 8.25f, FontStyle.Regular);
    public static readonly Font FontMetricValue = new("Segoe UI Semibold", 18.5f, FontStyle.Bold);
    public static readonly Font FontMono = new("Consolas", 9f, FontStyle.Regular);

    public static void SetLightMode(bool light)
    {
        IsLight = light;
        if (light)
        {
            BgCanvas = Color.FromArgb(241, 245, 250);
            BgCanvasBottom = Color.FromArgb(232, 238, 248);
            BgSidebar = Color.FromArgb(233, 240, 249);
            BgHeader = Color.FromArgb(252, 253, 255);
            BgCard = Color.FromArgb(255, 255, 255);
            BgCardElevated = Color.FromArgb(226, 235, 248);
            BgInput = Color.FromArgb(244, 247, 252);
            BorderSubtle = Color.FromArgb(202, 214, 230);

            TextPrimary = Color.FromArgb(15, 23, 42);
            TextSecondary = Color.FromArgb(71, 85, 105);
            TextMuted = Color.FromArgb(100, 116, 139);

            GridAltRow = Color.FromArgb(247, 250, 253);
            GridSelection = Color.FromArgb(219, 234, 254);
            GridLine = Color.FromArgb(226, 232, 240);
        }
        else
        {
            BgCanvas = Color.FromArgb(10, 16, 32);
            BgCanvasBottom = Color.FromArgb(15, 24, 48);
            BgSidebar = Color.FromArgb(13, 20, 38);
            BgHeader = Color.FromArgb(12, 19, 36);
            BgCard = Color.FromArgb(17, 26, 48);
            BgCardElevated = Color.FromArgb(26, 39, 70);
            BgInput = Color.FromArgb(12, 18, 34);
            BorderSubtle = Color.FromArgb(40, 56, 92);

            TextPrimary = Color.FromArgb(241, 245, 249);
            TextSecondary = Color.FromArgb(160, 178, 208);
            TextMuted = Color.FromArgb(110, 130, 162);

            GridAltRow = Color.FromArgb(15, 23, 44);
            GridSelection = Color.FromArgb(32, 52, 92);
            GridLine = Color.FromArgb(29, 42, 70);
        }
    }

    public static Color BlendColor(Color bg, Color fg, double alpha)
        => Color.FromArgb(
            Math.Clamp((int)(bg.R * (1.0 - alpha) + fg.R * alpha), 0, 255),
            Math.Clamp((int)(bg.G * (1.0 - alpha) + fg.G * alpha), 0, 255),
            Math.Clamp((int)(bg.B * (1.0 - alpha) + fg.B * alpha), 0, 255));

    public static unsafe void ApplyNativeDarkTitleBar(IntPtr hwnd, bool dark = true)
    {
        if (hwnd == IntPtr.Zero) return;
        try
        {
            int useDark = dark ? 1 : 0;
            PInvoke.DwmSetWindowAttribute(
                new HWND(hwnd),
                (DWMWINDOWATTRIBUTE)20,
                &useDark,
                sizeof(int));
        }
        catch
        {
        }
    }

    public static void EnableDoubleBuffering(Control control)
    {
        typeof(Control)
            .GetProperty("DoubleBuffered", BindingFlags.Instance | BindingFlags.NonPublic)
            ?.SetValue(control, true, null);
    }

    public static PillButton CreateButton(string text, Color backColor, int width = 140, int height = 34, AppGlyph? glyph = null)
    {
        var btn = new PillButton(text, width, height) { Glyph = glyph };
        btn.SetSolidStyle(backColor);
        return btn;
    }

    public static DataGridView CreateDarkGrid()
    {
        var grid = new DataGridView
        {
            Dock = DockStyle.Fill,
            BorderStyle = BorderStyle.None,
            CellBorderStyle = DataGridViewCellBorderStyle.SingleHorizontal,
            EnableHeadersVisualStyles = false,
            RowHeadersVisible = false,
            AllowUserToAddRows = false,
            AllowUserToDeleteRows = false,
            AllowUserToResizeRows = false,
            ReadOnly = true,
            SelectionMode = DataGridViewSelectionMode.FullRowSelect,
            MultiSelect = false,
            AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.Fill,
            Font = FontBody,
            RowTemplate = { Height = 30 }
        };

        EnableDoubleBuffering(grid);
        ApplyThemeToGrid(grid);
        return grid;
    }

    public static void ApplyThemeToGrid(DataGridView grid)
    {
        grid.BackgroundColor = BgCard;
        grid.GridColor = GridLine;

        grid.ColumnHeadersDefaultCellStyle = new DataGridViewCellStyle
        {
            BackColor = BgCard,
            ForeColor = TextSecondary,
            SelectionBackColor = BgCard,
            SelectionForeColor = TextSecondary,
            Font = FontBodyBold,
            Padding = new Padding(6, 6, 6, 6)
        };
        grid.ColumnHeadersHeight = 32;
        grid.ColumnHeadersBorderStyle = DataGridViewHeaderBorderStyle.Single;

        grid.DefaultCellStyle = new DataGridViewCellStyle
        {
            BackColor = BgCard,
            ForeColor = TextPrimary,
            SelectionBackColor = GridSelection,
            SelectionForeColor = TextPrimary,
            Padding = new Padding(6, 3, 6, 3)
        };
        grid.AlternatingRowsDefaultCellStyle = new DataGridViewCellStyle
        {
            BackColor = GridAltRow,
            ForeColor = TextPrimary,
            SelectionBackColor = GridSelection,
            SelectionForeColor = TextPrimary,
            Padding = new Padding(6, 3, 6, 3)
        };
    }

    public static GraphicsPath CreateRoundedRect(Rectangle bounds, int radius)
    {
        int d = radius * 2;
        var path = new GraphicsPath();
        if (radius <= 0)
        {
            path.AddRectangle(bounds);
            return path;
        }
        path.AddArc(bounds.X, bounds.Y, d, d, 180, 90);
        path.AddArc(bounds.Right - d, bounds.Y, d, d, 270, 90);
        path.AddArc(bounds.Right - d, bounds.Bottom - d, d, d, 0, 90);
        path.AddArc(bounds.X, bounds.Bottom - d, d, d, 90, 90);
        path.CloseFigure();
        return path;
    }

    public static void StyleComboBox(ComboBox cmb)
    {
        cmb.FlatStyle = FlatStyle.Flat;
        cmb.DrawMode = DrawMode.OwnerDrawFixed;
        cmb.ItemHeight = 22;
        cmb.BackColor = BgInput;
        cmb.ForeColor = TextPrimary;

        if (!Equals(cmb.Tag, "styled-combo"))
        {
            cmb.Tag = "styled-combo";
            cmb.DrawItem += (_, e) =>
            {
                if (e.Index < 0 || e.Index >= cmb.Items.Count)
                {
                    using var bg = new SolidBrush(BgInput);
                    e.Graphics.FillRectangle(bg, e.Bounds);
                    return;
                }
                bool selected = (e.State & DrawItemState.Selected) != 0;
                Color bgCol = selected ? GridSelection : BgInput;
                using var fill = new SolidBrush(bgCol);
                e.Graphics.FillRectangle(fill, e.Bounds);
                string txt = cmb.GetItemText(cmb.Items[e.Index]) ?? string.Empty;
                TextRenderer.DrawText(e.Graphics, txt, cmb.Font,
                    new Rectangle(e.Bounds.X + 6, e.Bounds.Y, Math.Max(10, e.Bounds.Width - 10), e.Bounds.Height),
                    TextPrimary, TextFormatFlags.VerticalCenter | TextFormatFlags.Left | TextFormatFlags.NoPrefix | TextFormatFlags.EndEllipsis);
            };
        }
    }

    public static Color GetStateAccent(GuardEngineState state, bool isDryRun, bool hasHangOrRescue, bool isLearning = false)
    {
        if (state == GuardEngineState.Paused) return SlateGray;
        if (hasHangOrRescue) return CoralRed;
        if (isLearning || (isDryRun && state == GuardEngineState.Alerted)) return SkyCyan;
        return state == GuardEngineState.Alerted ? Amber : Emerald;
    }
}

internal static partial class TrayIconFactory
{
    [LibraryImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool DestroyIcon(nint hIcon);

    public static Icon CreateShieldTrayIcon(Color accentColor, bool isDryRun)
    {
        using var bmp = new Bitmap(32, 32);
        using (var g = Graphics.FromImage(bmp))
        {
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.Clear(Color.Transparent);

            PointF[] shield =
            [
                new(16, 2),
                new(28, 6),
                new(27, 17),
                new(16, 29),
                new(5, 17),
                new(4, 6)
            ];

            using var fillBrush = new SolidBrush(Color.FromArgb(235, accentColor));
            using var borderPen = new Pen(isDryRun ? Color.FromArgb(56, 189, 248) : Color.White, 2.0f);
            g.FillPolygon(fillBrush, shield);
            g.DrawPolygon(borderPen, shield);

            using var glyphPen = new Pen(Color.FromArgb(15, 20, 28), 2.6f)
            {
                StartCap = LineCap.Round,
                EndCap = LineCap.Round,
                LineJoin = LineJoin.Round
            };
            PointF[] pulse =
            [
                new(9, 16),
                new(13, 16),
                new(15, 10),
                new(18, 21),
                new(20, 15),
                new(23, 15)
            ];
            g.DrawLines(glyphPen, pulse);
        }

        IntPtr hIcon = bmp.GetHicon();
        try
        {
            using var wrapped = Icon.FromHandle(hIcon);
            return (Icon)wrapped.Clone();
        }
        finally
        {
            DestroyIcon(hIcon);
        }
    }
}
