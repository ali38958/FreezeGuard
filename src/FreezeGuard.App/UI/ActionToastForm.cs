using System.Drawing;
using System.Windows.Forms;
using FreezeGuard.Core.Contracts;

namespace FreezeGuard.App.UI;

/// <summary>
/// Non-stealing floating bottom-right actionable toast notification.
/// Allows the user to click [Undo], [Never Touch App], [Open Hang Doctor], or [Enable Live Protection] directly.
/// </summary>
internal sealed class ActionToastForm : Form
{
    private const int WS_EX_NOACTIVATE = 0x08000000;
    private readonly System.Windows.Forms.Timer _autoCloseTimer;
    private int _ticksRemaining = 17; // ~8.5 seconds at 500ms interval

    protected override bool ShowWithoutActivation => true;

    protected override CreateParams CreateParams
    {
        get
        {
            var cp = base.CreateParams;
            cp.ExStyle |= WS_EX_NOACTIVATE;
            return cp;
        }
    }

    public ActionToastForm(
        ToastRequest request,
        Action<ToastRequest> onUndo,
        Action<ToastRequest> onNeverTouch,
        Action onOpenHangDoctor,
        Action onApproveHeadroom,
        Action onEnableLiveProtection,
        Action onOpenDashboard)
    {
        FormBorderStyle = FormBorderStyle.None;
        StartPosition = FormStartPosition.Manual;
        ShowInTaskbar = false;
        TopMost = true;
        Size = new Size(390, 140);
        BackColor = DarkTheme.BgCard;
        ForeColor = DarkTheme.TextPrimary;
        Font = DarkTheme.FontBody;
        Padding = new Padding(14, 10, 14, 10);

        Color accent = request.Kind switch
        {
            ToastKind.Hang => DarkTheme.CoralRed,
            ToastKind.Mitigation => DarkTheme.Amber,
            ToastKind.Headroom or ToastKind.Learning => DarkTheme.SkyCyan,
            _ => DarkTheme.Emerald
        };

        Paint += (_, e) =>
        {
            using var borderPen = new Pen(DarkTheme.BorderSubtle, 1.5f);
            e.Graphics.DrawRectangle(borderPen, 0, 0, Width - 1, Height - 1);
            using var stripBrush = new SolidBrush(accent);
            e.Graphics.FillRectangle(stripBrush, 0, 0, 5, Height);
        };

        var lblTitle = new Label
        {
            Text = request.Title,
            Font = DarkTheme.FontBodyBold,
            ForeColor = accent,
            Location = new Point(16, 10),
            Size = new Size(330, 22),
            UseMnemonic = false
        };

        var btnCloseX = new Button
        {
            Text = "✕",
            Location = new Point(354, 8),
            Size = new Size(26, 24),
            FlatStyle = FlatStyle.Flat,
            BackColor = DarkTheme.BgCard,
            ForeColor = DarkTheme.TextMuted,
            Cursor = Cursors.Hand,
            UseMnemonic = false
        };
        btnCloseX.FlatAppearance.BorderSize = 0;
        btnCloseX.Click += (_, _) => Close();

        var lblBody = new Label
        {
            Text = request.Body,
            ForeColor = DarkTheme.TextPrimary,
            Font = DarkTheme.FontSmall,
            Location = new Point(16, 34),
            Size = new Size(360, 48),
            UseMnemonic = false
        };

        var btnBar = new FlowLayoutPanel
        {
            Location = new Point(16, 92),
            Size = new Size(362, 36),
            FlowDirection = FlowDirection.LeftToRight,
            WrapContents = false,
            BackColor = Color.Transparent
        };

        if (request.Kind == ToastKind.Mitigation)
        {
            var bUndo = DarkTheme.CreateButton("Undo", DarkTheme.Indigo, 84, 30);
            bUndo.Margin = new Padding(0, 3, 8, 0);
            bUndo.Click += (_, _) => { onUndo(request); Close(); };

            var bNever = DarkTheme.CreateButton("Never Touch", Color.FromArgb(71, 85, 105), 118, 30);
            bNever.Margin = new Padding(0, 3, 8, 0);
            bNever.Click += (_, _) => { onNeverTouch(request); Close(); };

            var bDismiss = DarkTheme.CreateButton("Dismiss", Color.FromArgb(51, 65, 85), 84, 30);
            bDismiss.Margin = new Padding(0, 3, 0, 0);
            bDismiss.Click += (_, _) => Close();

            btnBar.Controls.AddRange([bUndo, bNever, bDismiss]);
        }
        else if (request.Kind == ToastKind.Hang)
        {
            var bOpen = DarkTheme.CreateButton("Open Hang Doctor", DarkTheme.CoralRed, 152, 30);
            bOpen.Margin = new Padding(0, 3, 8, 0);
            bOpen.Click += (_, _) => { onOpenHangDoctor(); Close(); };

            var bDismiss = DarkTheme.CreateButton("Dismiss", Color.FromArgb(51, 65, 85), 88, 30);
            bDismiss.Margin = new Padding(0, 3, 0, 0);
            bDismiss.Click += (_, _) => Close();

            btnBar.Controls.AddRange([bOpen, bDismiss]);
        }
        else if (request.Kind == ToastKind.Headroom)
        {
            var bReserve = DarkTheme.CreateButton("Leave 1 Core Free", DarkTheme.Amber, 150, 30);
            bReserve.Margin = new Padding(0, 3, 8, 0);
            bReserve.Click += (_, _) => { onApproveHeadroom(); Close(); };

            var bDismiss = DarkTheme.CreateButton("Dismiss", Color.FromArgb(51, 65, 85), 88, 30);
            bDismiss.Margin = new Padding(0, 3, 0, 0);
            bDismiss.Click += (_, _) => Close();

            btnBar.Controls.AddRange([bReserve, bDismiss]);
        }
        else if (request.Kind == ToastKind.Learning)
        {
            var bEnable = DarkTheme.CreateButton("Enable Live Protection", DarkTheme.Emerald, 175, 30);
            bEnable.Margin = new Padding(0, 3, 8, 0);
            bEnable.Click += (_, _) => { onEnableLiveProtection(); Close(); };

            var bReview = DarkTheme.CreateButton("Review", DarkTheme.Indigo, 84, 30);
            bReview.Margin = new Padding(0, 3, 0, 0);
            bReview.Click += (_, _) => { onOpenDashboard(); Close(); };

            btnBar.Controls.AddRange([bEnable, bReview]);
        }
        else
        {
            var bOk = DarkTheme.CreateButton("OK", Color.FromArgb(51, 65, 85), 84, 30);
            bOk.Margin = new Padding(0, 3, 0, 0);
            bOk.Click += (_, _) => Close();
            btnBar.Controls.Add(bOk);
        }

        Controls.AddRange([lblTitle, btnCloseX, lblBody, btnBar]);

        var workArea = Screen.PrimaryScreen?.WorkingArea ?? new Rectangle(0, 0, 1280, 720);
        Location = new Point(workArea.Right - Width - 18, workArea.Bottom - Height - 18);

        _autoCloseTimer = new System.Windows.Forms.Timer { Interval = 500 };
        _autoCloseTimer.Tick += (_, _) =>
        {
            if (Bounds.Contains(Cursor.Position))
                return;
            if (--_ticksRemaining <= 0)
            {
                _autoCloseTimer.Stop();
                Close();
            }
        };
        _autoCloseTimer.Start();
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
            _autoCloseTimer.Dispose();
        base.Dispose(disposing);
    }
}
