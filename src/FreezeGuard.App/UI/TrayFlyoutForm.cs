using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;
using FreezeGuard.Core.Contracts;
using FreezeGuard.Engine;

namespace FreezeGuard.App.UI;

/// <summary>
/// Compact midnight-indigo glassmorphic system tray flyout opened on left-click of the tray icon.
/// </summary>
internal sealed class TrayFlyoutForm : Form
{
    private readonly FreezeGuardHost _host;
    private readonly Action _openDashboard;

    private PillBadgeLabel _pillState = null!;
    private PillBadgeLabel _pillContext = null!;
    private Label _lblMetrics = null!;
    private Label _lblImpact = null!;
    private PillButton _btnPause1h = null!;
    private PillButton _btnDryRun = null!;
    private PillButton _btnRestoreAll = null!;

    public bool PinForSnapshot { get; set; }

    public TrayFlyoutForm(FreezeGuardHost host, Action openDashboard)
    {
        _host = host;
        _openDashboard = openDashboard;

        FormBorderStyle = FormBorderStyle.None;
        StartPosition = FormStartPosition.Manual;
        ShowInTaskbar = false;
        TopMost = true;
        Size = new Size(382, 326);
        BackColor = DarkTheme.BgCard;
        ForeColor = DarkTheme.TextPrimary;
        Font = DarkTheme.FontBody;
        KeyPreview = true;
        DarkTheme.EnableDoubleBuffering(this);

        Paint += (_, e) =>
        {
            var g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            using var bg = new LinearGradientBrush(ClientRectangle, DarkTheme.BgCard, DarkTheme.BgSidebar, LinearGradientMode.Vertical);
            g.FillRectangle(bg, ClientRectangle);
            using var pen = new Pen(DarkTheme.BorderSubtle, 1.5f);
            g.DrawRectangle(pen, 0, 0, Width - 1, Height - 1);
            VectorIcons.DrawBrandLogo(g, new Rectangle(14, 10, 26, 28));
        };

        KeyDown += (_, e) => { if (e.KeyCode == Keys.Escape) Hide(); };
        Deactivate += (_, _) => { if (!PinForSnapshot) Hide(); };

        BuildLayout();
    }

    private void BuildLayout()
    {
        var lblHeader = new Label
        {
            Text = "FreezeGuard",
            Font = DarkTheme.FontSection,
            ForeColor = DarkTheme.TextPrimary,
            Location = new Point(46, 14),
            AutoSize = true,
            BackColor = Color.Transparent,
            UseMnemonic = false
        };

        _pillState = new PillBadgeLabel("CALM", width: 215, height: 28) { Location = new Point(14, 46) };
        _pillContext = new PillBadgeLabel("Mode: Work", width: 125, height: 28)
        {
            Location = new Point(242, 46),
            ShowDot = false,
            Font = DarkTheme.FontSmall
        };
        _pillContext.UpdateBadge("Mode: Work", DarkTheme.SkyCyan, showDot: false, customFill: DarkTheme.BgCardElevated);

        var metricsBox = new Panel
        {
            Location = new Point(14, 84),
            Size = new Size(354, 70),
            BackColor = DarkTheme.BgInput,
            Padding = new Padding(12, 10, 12, 8)
        };
        _lblMetrics = new Label
        {
            Dock = DockStyle.Fill,
            Font = DarkTheme.FontMono,
            ForeColor = DarkTheme.TextPrimary,
            UseMnemonic = false,
            Text = "CPU: --%   Free RAM: --%\nOvershoot: -- ms   Modified: 0"
        };
        metricsBox.Controls.Add(_lblMetrics);

        _lblImpact = new Label
        {
            Location = new Point(14, 162),
            Size = new Size(354, 44),
            Font = DarkTheme.FontSmall,
            ForeColor = DarkTheme.TextSecondary,
            UseMnemonic = false,
            Text = "Everything has stayed smooth."
        };

        _btnPause1h = DarkTheme.CreateButton("Pause 1 h", Color.FromArgb(42, 56, 86), 108, 34);
        _btnPause1h.Location = new Point(14, 214);
        _btnPause1h.Click += (_, _) =>
        {
            if (_host.IsPaused) _host.SetPaused(false);
            else _host.PauseFor(TimeSpan.FromHours(1));
            RefreshFromState(_host.LatestState);
        };

        _btnDryRun = DarkTheme.CreateButton("Dry-Run: Off", Color.FromArgb(42, 56, 86), 120, 34);
        _btnDryRun.Location = new Point(130, 214);
        _btnDryRun.Click += (_, _) =>
        {
            _host.SetDryRun(!_host.ConfigStore.Current.DryRun);
            RefreshFromState(_host.LatestState);
        };

        _btnRestoreAll = DarkTheme.CreateButton("Restore (0)", DarkTheme.Indigo, 110, 34, AppGlyph.RestoreUndo);
        _btnRestoreAll.Location = new Point(258, 214);
        _btnRestoreAll.SetGradientStyle(DarkTheme.Indigo, Color.FromArgb(67, 56, 202), Color.FromArgb(129, 140, 248));
        _btnRestoreAll.Click += (_, _) =>
        {
            _host.RestoreAllNow("Tray Flyout Restore All");
            RefreshFromState(_host.LatestState);
        };

        var btnOpen = new PillButton("Open Full Dashboard", 354, 38) { Location = new Point(14, 264) };
        btnOpen.SetGradientStyle(Color.FromArgb(37, 99, 235), Color.FromArgb(59, 130, 246), Color.FromArgb(120, 180, 255));
        btnOpen.Click += (_, _) =>
        {
            Hide();
            _openDashboard();
        };

        Controls.AddRange([lblHeader, _pillState, _pillContext, metricsBox, _lblImpact, _btnPause1h, _btnDryRun, _btnRestoreAll, btnOpen]);
    }

    public void PositionNearTrayAndShow(EngineTickState? state)
    {
        RefreshFromState(state);
        var wa = Screen.PrimaryScreen?.WorkingArea ?? new Rectangle(0, 0, 1280, 720);
        Location = new Point(wa.Right - Width - 12, wa.Bottom - Height - 12);
        Show();
        Activate();
    }

    public void RefreshFromState(EngineTickState? state)
    {
        if (state is null)
            return;

        var snap = state.Snapshot;
        var cfg = state.Config;
        bool hasActiveRescue = state.SuspendedCount > 0;
        var accent = hasActiveRescue
            ? DarkTheme.CoralRed
            : (state.ActiveHangs.Count > 0 && snap.EngineState == GuardEngineState.Calm
                ? DarkTheme.Amber
                : DarkTheme.GetStateAccent(snap.EngineState, cfg.DryRun, hasActiveRescue, state.Learning.State != LearningState.Off));

        string pauseNote = state.PausedUntilUtc.HasValue
            ? $" (until {state.PausedUntilUtc.Value.ToLocalTime():HH:mm})"
            : string.Empty;
        string hangSuffix = state.ActiveHangs.Count > 0 ? $" • {state.ActiveHangs.Count} Hang" : string.Empty;

        string stateText = snap.EngineState == GuardEngineState.Paused
            ? $"PAUSED{pauseNote}"
            : state.Learning.State == LearningState.Learning
                ? $"LEARNING (Sim){hangSuffix}"
                : cfg.DryRun
                    ? $"DRY-RUN • {snap.EngineState}{hangSuffix}"
                    : $"{snap.EngineState.ToString().ToUpperInvariant()} ({cfg.GlobalMode}){hangSuffix}";

        _pillState.UpdateBadge(stateText, accent, showDot: true);
        _pillContext.UpdateBadge($"Mode: {state.Context.Label}", DarkTheme.SkyCyan, showDot: false, customFill: DarkTheme.BgCardElevated);

        _lblMetrics.Text =
            $"CPU: {snap.TotalCpuPercent,5:F1}%   Free RAM: {snap.AvailableRamPercent,5:F1}%\n" +
            $"Overshoot: {snap.SchedulerOvershootMs,4:F1} ms   Active: {state.ActiveJournalEntries.Count}";
        _lblImpact.Text = state.Impact.Headline;

        _btnPause1h.Text = _host.IsPaused ? "Resume" : "Pause 1 h";
        _btnDryRun.Text = cfg.DryRun ? "Dry-Run: On" : "Dry-Run: Off";
        _btnRestoreAll.Text = $"Restore ({state.ActiveJournalEntries.Count})";
    }
}
