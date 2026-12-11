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
    public static readonly Color BgCanvas = Color.FromArgb(15, 20, 28);
    public static readonly Color BgSidebar = Color.FromArgb(19, 26, 37);
    public static readonly Color BgHeader = Color.FromArgb(20, 27, 39);
    public static readonly Color BgCard = Color.FromArgb(24, 33, 47);
    public static readonly Color BgCardElevated = Color.FromArgb(31, 42, 60);
    public static readonly Color BgInput = Color.FromArgb(14, 19, 27);
    public static readonly Color BorderSubtle = Color.FromArgb(42, 56, 76);

    public static readonly Color TextPrimary = Color.FromArgb(241, 245, 249);
    public static readonly Color TextSecondary = Color.FromArgb(148, 163, 184);
    public static readonly Color TextMuted = Color.FromArgb(100, 116, 139);

    public static readonly Color Emerald = Color.FromArgb(16, 185, 129);
    public static readonly Color Amber = Color.FromArgb(245, 158, 11);
    public static readonly Color CoralRed = Color.FromArgb(239, 68, 68);
    public static readonly Color SkyCyan = Color.FromArgb(56, 189, 248);
    public static readonly Color Indigo = Color.FromArgb(99, 102, 241);
    public static readonly Color SlateGray = Color.FromArgb(100, 116, 139);

    public static readonly Font FontTitle = new("Segoe UI Semibold", 13f, FontStyle.Bold);
    public static readonly Font FontSection = new("Segoe UI Semibold", 10.5f, FontStyle.Bold);
    public static readonly Font FontBody = new("Segoe UI", 9.25f, FontStyle.Regular);
    public static readonly Font FontBodyBold = new("Segoe UI Semibold", 9.25f, FontStyle.Bold);
    public static readonly Font FontSmall = new("Segoe UI", 8.25f, FontStyle.Regular);
    public static readonly Font FontMetricValue = new("Segoe UI Semibold", 18f, FontStyle.Bold);
    public static readonly Font FontMono = new("Consolas", 9f, FontStyle.Regular);

    public static unsafe void ApplyNativeDarkTitleBar(IntPtr hwnd)
    {
        if (hwnd == IntPtr.Zero) return;
        try
        {
            int useDark = 1;
            // DWMWA_USE_IMMERSIVE_DARK_MODE = 20 (Win10 20H1+ including 19045, and Win11)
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

    public static Button CreateButton(string text, Color backColor, int width = 140, int height = 34)
    {
        var btn = new Button
        {
            Text = text,
            Size = new Size(width, height),
            FlatStyle = FlatStyle.Flat,
            BackColor = backColor,
            ForeColor = Color.White,
            Font = FontBodyBold,
            Cursor = Cursors.Hand
        };
        btn.FlatAppearance.BorderSize = 1;
        btn.FlatAppearance.BorderColor = Color.FromArgb(
            Math.Min(255, backColor.R + 25),
            Math.Min(255, backColor.G + 25),
            Math.Min(255, backColor.B + 25));
        return btn;
    }

    public static DataGridView CreateDarkGrid()
    {
        var grid = new DataGridView
        {
            Dock = DockStyle.Fill,
            BackgroundColor = BgCard,
            BorderStyle = BorderStyle.None,
            CellBorderStyle = DataGridViewCellBorderStyle.SingleHorizontal,
            GridColor = Color.FromArgb(33, 44, 61),
            EnableHeadersVisualStyles = false,
            RowHeadersVisible = false,
            AllowUserToAddRows = false,
            AllowUserToDeleteRows = false,
            AllowUserToResizeRows = false,
            ReadOnly = true,
            SelectionMode = DataGridViewSelectionMode.FullRowSelect,
            MultiSelect = false,
            AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.Fill,
            Font = FontBody
        };

        EnableDoubleBuffering(grid);

        grid.ColumnHeadersDefaultCellStyle = new DataGridViewCellStyle
        {
            BackColor = BgSidebar,
            ForeColor = TextSecondary,
            SelectionBackColor = BgSidebar,
            SelectionForeColor = TextSecondary,
            Font = FontBodyBold,
            Padding = new Padding(6, 6, 6, 6)
        };
        grid.ColumnHeadersHeight = 34;
        grid.ColumnHeadersBorderStyle = DataGridViewHeaderBorderStyle.Single;

        grid.DefaultCellStyle = new DataGridViewCellStyle
        {
            BackColor = BgCard,
            ForeColor = TextPrimary,
            SelectionBackColor = Color.FromArgb(38, 56, 84),
            SelectionForeColor = Color.White,
            Padding = new Padding(6, 3, 6, 3)
        };
        grid.AlternatingRowsDefaultCellStyle = new DataGridViewCellStyle
        {
            BackColor = Color.FromArgb(21, 29, 42),
            ForeColor = TextPrimary,
            SelectionBackColor = Color.FromArgb(38, 56, 84),
            SelectionForeColor = Color.White,
            Padding = new Padding(6, 3, 6, 3)
        };
        grid.RowTemplate.Height = 29;

        return grid;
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

    public static Color GetStateAccent(GuardEngineState state, bool isDryRun, bool hasHangOrRescue)
    {
        if (hasHangOrRescue) return CoralRed;
        if (state == GuardEngineState.Paused) return SlateGray;
        if (isDryRun && state == GuardEngineState.Alerted) return SkyCyan;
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

            // Outer shield polygon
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
            using var borderPen = new Pen(isDryRun ? DarkTheme.SkyCyan : Color.White, 2.0f);
            g.FillPolygon(fillBrush, shield);
            g.DrawPolygon(borderPen, shield);

            // Inner pulse / check glyph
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
