using System.Drawing;
using System.Windows.Forms;
using FreezeGuard.Core.Contracts;
using FreezeGuard.Engine;

namespace FreezeGuard.App.UI;

/// <summary>
/// Compact Windows-style system tray flyout opened on single left-click of the tray icon.
/// Gives immediate visibility into CPU / RAM / Latency / Context and one-click Pause 1h, Restore All, or Open Dashboard.
/// </summary>
internal sealed class TrayFlyoutForm : Form
{
    private readonly FreezeGuardHost _host;
    private readonly Action _openDashboard;

    private Label _lblState = null!;
    private Label _lblContext = null!;
    private Label _lblMetrics = null!;
    private Label _lblImpact = null!;
    private Button _btnPause1h = null!;
    private Button _btnDryRun = null!;
    private Button _btnRestoreAll = null!;

    public bool PinForSnapshot { get; set; }

    public TrayFlyoutForm(FreezeGuardHost host, Action openDashboard)
    {
        _host = host;
        _openDashboard = openDashboard;

        FormBorderStyle = FormBorderStyle.None;
        StartPosition = FormStartPosition.Manual;
        ShowInTaskbar = false;
        TopMost = true;
        Size = new Size(376, 314);
        BackColor = DarkTheme.BgCard;
        ForeColor = DarkTheme.TextPrimary;
        Font = DarkTheme.FontBody;
        KeyPreview = true;

        Paint += (_, e) =>
        {
            using var pen = new Pen(DarkTheme.BorderSubtle, 1.5f);
            e.Graphics.DrawRectangle(pen, 0, 0, Width - 1, Height - 1);
        };

        KeyDown += (_, e) =>
        {
            if (e.KeyCode == Keys.Escape)
                Hide();
        };

        Deactivate += (_, _) =>
        {
            if (!PinForSnapshot)
                Hide();
        };

        BuildLayout();
    }

    private void BuildLayout()
    {
        var lblHeader = new Label
        {
            Text = "FREEZEGUARD",
            Font = DarkTheme.FontSection,
            ForeColor = DarkTheme.TextPrimary,
            Location = new Point(14, 12),
            AutoSize = true
        };

        _lblState = new Label
        {
            Text = "● CALM",
            Font = DarkTheme.FontBodyBold,
            ForeColor = DarkTheme.Emerald,
            Location = new Point(16, 40),
            Size = new Size(218, 24),
            UseMnemonic = false
        };

        _lblContext = new Label
        {
            Text = "Context: Work",
            Font = DarkTheme.FontSmall,
            ForeColor = DarkTheme.SkyCyan,
            TextAlign = ContentAlignment.MiddleRight,
            Location = new Point(238, 40),
            Size = new Size(122, 22),
            UseMnemonic = false
        };

        var metricsBox = new Panel
        {
            Location = new Point(14, 70),
            Size = new Size(348, 72),
            BackColor = DarkTheme.BgInput,
            Padding = new Padding(10, 8, 10, 8)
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
            Location = new Point(14, 150),
            Size = new Size(348, 44),
            Font = DarkTheme.FontSmall,
            ForeColor = DarkTheme.TextSecondary,
            UseMnemonic = false,
            Text = "Everything has stayed smooth."
        };

        _btnPause1h = DarkTheme.CreateButton("Pause 1 h", Color.FromArgb(51, 65, 85), 104, 32);
        _btnPause1h.Location = new Point(14, 206);
        _btnPause1h.Click += (_, _) =>
        {
            if (_host.IsPaused)
                _host.SetPaused(false);
            else
                _host.PauseFor(TimeSpan.FromHours(1));
            RefreshFromState(_host.LatestState);
        };

        _btnDryRun = DarkTheme.CreateButton("Dry-Run: Off", Color.FromArgb(51, 65, 85), 120, 32);
        _btnDryRun.Location = new Point(126, 206);
        _btnDryRun.Click += (_, _) =>
        {
            _host.SetDryRun(!_host.ConfigStore.Current.DryRun);
            RefreshFromState(_host.LatestState);
        };

        _btnRestoreAll = DarkTheme.CreateButton("Restore (0)", DarkTheme.Indigo, 108, 32);
        _btnRestoreAll.Location = new Point(254, 206);
        _btnRestoreAll.Click += (_, _) =>
        {
            _host.RestoreAllNow("Tray Flyout Restore All");
            RefreshFromState(_host.LatestState);
        };

        var btnOpen = DarkTheme.CreateButton("Open Full Dashboard", DarkTheme.Emerald, 348, 38);
        btnOpen.Location = new Point(14, 252);
        btnOpen.Click += (_, _) =>
        {
            Hide();
            _openDashboard();
        };

        Controls.AddRange([lblHeader, _lblState, _lblContext, metricsBox, _lblImpact, _btnPause1h, _btnDryRun, _btnRestoreAll, btnOpen]);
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
        bool hasHang = state.ActiveHangs.Count > 0 || state.SuspendedCount > 0;
        var accent = DarkTheme.GetStateAccent(snap.EngineState, cfg.DryRun, hasHang, state.Learning.State != LearningState.Off);

        string pauseNote = state.PausedUntilUtc.HasValue
            ? $" (until {state.PausedUntilUtc.Value.ToLocalTime():HH:mm})"
            : string.Empty;

        string hangSuffix = state.ActiveHangs.Count > 0 ? $" • {state.ActiveHangs.Count} Hang" : string.Empty;
        _lblState.Text = snap.EngineState == GuardEngineState.Paused
            ? $"⏸ PAUSED{pauseNote}"
            : state.Learning.State == LearningState.Learning
                ? $"◈ LEARNING (Simulating){hangSuffix}"
                : cfg.DryRun
                    ? $"◈ DRY-RUN • {snap.EngineState}{hangSuffix}"
                    : $"● {snap.EngineState.ToString().ToUpperInvariant()} ({cfg.GlobalMode}){hangSuffix}";
        _lblState.ForeColor = accent;

        _lblContext.Text = $"Mode: {state.Context.Label}";
        _lblMetrics.Text =
            $"CPU: {snap.TotalCpuPercent,5:F1}%   Free RAM: {snap.AvailableRamPercent,5:F1}%\n" +
            $"Overshoot: {snap.SchedulerOvershootMs,4:F1} ms   Active: {state.ActiveJournalEntries.Count}";
        _lblImpact.Text = state.Impact.Headline;

        _btnPause1h.Text = _host.IsPaused ? "Resume" : "Pause 1 h";
        _btnDryRun.Text = cfg.DryRun ? "Dry-Run: On" : "Dry-Run: Off";
        _btnRestoreAll.Text = $"Restore ({state.ActiveJournalEntries.Count})";
    }
}
