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

    public static Color BgCanvas { get; private set; } = Color.FromArgb(15, 20, 28);
    public static Color BgSidebar { get; private set; } = Color.FromArgb(19, 26, 37);
    public static Color BgHeader { get; private set; } = Color.FromArgb(20, 27, 39);
    public static Color BgCard { get; private set; } = Color.FromArgb(24, 33, 47);
    public static Color BgCardElevated { get; private set; } = Color.FromArgb(31, 42, 60);
    public static Color BgInput { get; private set; } = Color.FromArgb(14, 19, 27);
    public static Color BorderSubtle { get; private set; } = Color.FromArgb(42, 56, 76);

    public static Color TextPrimary { get; private set; } = Color.FromArgb(241, 245, 249);
    public static Color TextSecondary { get; private set; } = Color.FromArgb(148, 163, 184);
    public static Color TextMuted { get; private set; } = Color.FromArgb(100, 116, 139);

    public static Color GridAltRow { get; private set; } = Color.FromArgb(21, 29, 42);
    public static Color GridSelection { get; private set; } = Color.FromArgb(38, 56, 84);
    public static Color GridLine { get; private set; } = Color.FromArgb(33, 44, 61);

    public static Color Emerald => IsLight ? Color.FromArgb(5, 150, 105) : Color.FromArgb(16, 185, 129);
    public static Color Amber => IsLight ? Color.FromArgb(217, 119, 6) : Color.FromArgb(245, 158, 11);
    public static Color CoralRed => IsLight ? Color.FromArgb(220, 38, 38) : Color.FromArgb(239, 68, 68);
    public static Color SkyCyan => IsLight ? Color.FromArgb(2, 132, 199) : Color.FromArgb(56, 189, 248);
    public static Color Indigo => IsLight ? Color.FromArgb(79, 70, 229) : Color.FromArgb(99, 102, 241);
    public static Color SlateGray => Color.FromArgb(100, 116, 139);

    public static readonly Font FontTitle = new("Segoe UI Semibold", 13f, FontStyle.Bold);
    public static readonly Font FontSection = new("Segoe UI Semibold", 10f, FontStyle.Bold);
    public static readonly Font FontBody = new("Segoe UI", 9.25f, FontStyle.Regular);
    public static readonly Font FontBodyBold = new("Segoe UI Semibold", 9.25f, FontStyle.Bold);
    public static readonly Font FontSmall = new("Segoe UI", 8.25f, FontStyle.Regular);
    public static readonly Font FontMetricValue = new("Segoe UI Semibold", 17f, FontStyle.Bold);
    public static readonly Font FontMono = new("Consolas", 9f, FontStyle.Regular);

    public static void SetLightMode(bool light)
    {
        IsLight = light;
        if (light)
        {
            BgCanvas = Color.FromArgb(243, 246, 250);
            BgSidebar = Color.FromArgb(232, 238, 246);
            BgHeader = Color.FromArgb(255, 255, 255);
            BgCard = Color.FromArgb(255, 255, 255);
            BgCardElevated = Color.FromArgb(226, 234, 245);
            BgInput = Color.FromArgb(248, 250, 252);
            BorderSubtle = Color.FromArgb(203, 213, 225);

            TextPrimary = Color.FromArgb(15, 23, 42);
            TextSecondary = Color.FromArgb(71, 85, 105);
            TextMuted = Color.FromArgb(100, 116, 139);

            GridAltRow = Color.FromArgb(248, 250, 252);
            GridSelection = Color.FromArgb(219, 234, 254);
            GridLine = Color.FromArgb(226, 232, 240);
        }
        else
        {
            BgCanvas = Color.FromArgb(15, 20, 28);
            BgSidebar = Color.FromArgb(19, 26, 37);
            BgHeader = Color.FromArgb(20, 27, 39);
            BgCard = Color.FromArgb(24, 33, 47);
            BgCardElevated = Color.FromArgb(31, 42, 60);
            BgInput = Color.FromArgb(14, 19, 27);
            BorderSubtle = Color.FromArgb(42, 56, 76);

            TextPrimary = Color.FromArgb(241, 245, 249);
            TextSecondary = Color.FromArgb(148, 163, 184);
            TextMuted = Color.FromArgb(100, 116, 139);

            GridAltRow = Color.FromArgb(21, 29, 42);
            GridSelection = Color.FromArgb(38, 56, 84);
            GridLine = Color.FromArgb(33, 44, 61);
        }
    }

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
            Cursor = Cursors.Hand,
            UseMnemonic = false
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
            RowTemplate = { Height = 29 }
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

    public static Color GetStateAccent(GuardEngineState state, bool isDryRun, bool hasHangOrRescue, bool isLearning = false)
    {
        if (hasHangOrRescue) return CoralRed;
        if (state == GuardEngineState.Paused) return SlateGray;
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
