using System.Drawing;
using System.Windows.Forms;
using FreezeGuard.Core.Contracts;
using FreezeGuard.Engine;

namespace FreezeGuard.App.UI;

/// <summary>
/// Member 4: Always-on WinForms System Tray application context.
/// Updates dynamic state-colored shield icon, hosts quick-toggle context menu,
/// and surfaces non-intrusive tray notifications when minimized.
/// </summary>
internal sealed class TrayApplicationContext : ApplicationContext
{
    private readonly FreezeGuardHost _host;
    private readonly NotifyIcon _notifyIcon;
    private readonly MainDashboardForm _dashboard;

    private readonly ToolStripMenuItem _mnuStateHeader;
    private readonly ToolStripMenuItem _mnuPause;
    private readonly ToolStripMenuItem _mnuDryRun;
    private readonly ToolStripMenuItem _mnuModeLight;
    private readonly ToolStripMenuItem _mnuModeBalanced;
    private readonly ToolStripMenuItem _mnuModeAggressive;

    private Color _currentIconColor = DarkTheme.Emerald;
    private bool _currentIconDryRun;
    private Icon _activeTrayIcon;
    private DateTimeOffset _lastBalloonUtc = DateTimeOffset.MinValue;
    private bool _exiting;

    public TrayApplicationContext(FreezeGuardHost host, bool startMinimizedToTray)
    {
        _host = host;
        _activeTrayIcon = TrayIconFactory.CreateShieldTrayIcon(_currentIconColor, isDryRun: false);

        var menu = new ContextMenuStrip
        {
            BackColor = DarkTheme.BgCardElevated,
            ForeColor = DarkTheme.TextPrimary,
            Font = DarkTheme.FontBody,
            ShowImageMargin = true
        };

        _mnuStateHeader = new ToolStripMenuItem("FreezeGuard: Calm (Balanced)")
        {
            Enabled = false,
            Font = DarkTheme.FontBodyBold
        };

        var mnuOpen = new ToolStripMenuItem("Open Dashboard")
        {
            Font = DarkTheme.FontBodyBold,
            ForeColor = DarkTheme.TextPrimary
        };
        mnuOpen.Click += (_, _) => ShowDashboard();

        _mnuPause = new ToolStripMenuItem("Pause Protection")
        {
            CheckOnClick = false,
            ForeColor = DarkTheme.TextPrimary
        };
        _mnuPause.Click += (_, _) => _host.SetPaused(!_host.IsPaused);

        _mnuDryRun = new ToolStripMenuItem("Dry-Run Mode (Log Only)")
        {
            CheckOnClick = false,
            ForeColor = DarkTheme.TextPrimary
        };
        _mnuDryRun.Click += (_, _) => _host.SetDryRun(!_host.ConfigStore.Current.DryRun);

        var mnuModes = new ToolStripMenuItem("Global Mode") { ForeColor = DarkTheme.TextPrimary };
        _mnuModeLight = new ToolStripMenuItem("Light", null, (_, _) => _host.SetGlobalMode(GlobalGuardMode.Light));
        _mnuModeBalanced = new ToolStripMenuItem("Balanced (Default)", null, (_, _) => _host.SetGlobalMode(GlobalGuardMode.Balanced));
        _mnuModeAggressive = new ToolStripMenuItem("Aggressive", null, (_, _) => _host.SetGlobalMode(GlobalGuardMode.Aggressive));
        mnuModes.DropDownItems.AddRange([_mnuModeLight, _mnuModeBalanced, _mnuModeAggressive]);

        var mnuRestoreAll = new ToolStripMenuItem("Restore All Now") { ForeColor = DarkTheme.TextPrimary };
        mnuRestoreAll.Click += (_, _) => _host.RestoreAllNow("Restore All triggered from System Tray");

        var mnuExit = new ToolStripMenuItem("Exit & Restore All") { ForeColor = DarkTheme.CoralRed };
        mnuExit.Click += (_, _) => RequestFullExit();

        menu.Items.AddRange(
        [
            _mnuStateHeader,
            new ToolStripSeparator(),
            mnuOpen,
            _mnuPause,
            _mnuDryRun,
            mnuModes,
            new ToolStripSeparator(),
            mnuRestoreAll,
            mnuExit
        ]);

        _notifyIcon = new NotifyIcon
        {
            Icon = _activeTrayIcon,
            Text = "FreezeGuard — Calm",
            ContextMenuStrip = menu,
            Visible = true
        };
        _notifyIcon.DoubleClick += (_, _) => ShowDashboard();
        _notifyIcon.BalloonTipClicked += (_, _) => ShowDashboard();

        _dashboard = new MainDashboardForm(_host, RequestFullExit);

        _host.StateUpdated += OnHostStateUpdated;
        _host.Start();

        if (!startMinimizedToTray)
        {
            ShowDashboard();
        }
    }

    private void ShowDashboard()
    {
        if (_dashboard.IsDisposed) return;
        if (!_dashboard.Visible)
            _dashboard.Show();
        if (_dashboard.WindowState == FormWindowState.Minimized)
            _dashboard.WindowState = FormWindowState.Normal;
        _dashboard.BringToFront();
        _dashboard.Activate();
    }

    private void OnHostStateUpdated(EngineTickState state)
    {
        if (_exiting || _dashboard.IsDisposed) return;
        if (!_dashboard.IsHandleCreated)
        {
            // Force handle creation once so BeginInvoke marshals onto the WinForms UI thread cleanly even when hidden
            _ = _dashboard.Handle;
        }

        try
        {
            _dashboard.BeginInvoke(() => UpdateTrayUiOnMainThread(state));
        }
        catch
        {
        }
    }

    private void UpdateTrayUiOnMainThread(EngineTickState state)
    {
        if (_exiting) return;

        var snap = state.Snapshot;
        var cfg = state.Config;
        bool hasHangOrRescue = state.ActiveHangs.Count > 0 || state.SuspendedCount > 0;
        var targetColor = DarkTheme.GetStateAccent(snap.EngineState, cfg.DryRun, hasHangOrRescue);

        if (targetColor != _currentIconColor || cfg.DryRun != _currentIconDryRun)
        {
            var nextIcon = TrayIconFactory.CreateShieldTrayIcon(targetColor, cfg.DryRun);
            var oldIcon = _activeTrayIcon;
            _activeTrayIcon = nextIcon;
            _notifyIcon.Icon = nextIcon;
            oldIcon.Dispose();

            _currentIconColor = targetColor;
            _currentIconDryRun = cfg.DryRun;
        }

        string tooltip = $"FreezeGuard [{snap.EngineState}] CPU {snap.TotalCpuPercent:F0}% | Free RAM {snap.AvailableRamPercent:F0}% | Active: {state.ActiveJournalEntries.Count}";
        _notifyIcon.Text = tooltip.Length <= 63 ? tooltip : tooltip[..63];

        _mnuStateHeader.Text = $"State: {snap.EngineState} • {cfg.GlobalMode} ({state.ActiveJournalEntries.Count} modified)";
        _mnuPause.Checked = _host.IsPaused;
        _mnuDryRun.Checked = cfg.DryRun;
        _mnuModeLight.Checked = cfg.GlobalMode == GlobalGuardMode.Light;
        _mnuModeBalanced.Checked = cfg.GlobalMode == GlobalGuardMode.Balanced;
        _mnuModeAggressive.Checked = cfg.GlobalMode == GlobalGuardMode.Aggressive;

        // Surface helpful tray notification if dashboard is hidden and a Hang or Headroom prompt triggers
        if (!_dashboard.Visible && (DateTimeOffset.UtcNow - _lastBalloonUtc) > TimeSpan.FromSeconds(25))
        {
            if (state.ActiveHangs.Count > 0)
            {
                var h = state.ActiveHangs[0];
                _lastBalloonUtc = DateTimeOffset.UtcNow;
                _notifyIcon.ShowBalloonTip(
                    4000,
                    $"Hang Doctor: {h.CategoryLabel}",
                    $"{h.WindowTitle} is Not Responding. Click to inspect Wait Chain or use Rescue.",
                    ToolTipIcon.Warning);
            }
            else if (state.Alert.HeadroomPromptEligible && state.Alert.ForegroundSaturator is { } fg)
            {
                _lastBalloonUtc = DateTimeOffset.UtcNow;
                _notifyIcon.ShowBalloonTip(
                    4000,
                    "FreezeGuard Headroom Offer",
                    $"Active app {fg.DisplayName} is saturating CPU ({fg.CpuPercent:F0}%). Click to reserve 1 core for Windows.",
                    ToolTipIcon.Info);
            }
        }
    }

    private void RequestFullExit()
    {
        if (_exiting) return;
        _exiting = true;

        _host.StateUpdated -= OnHostStateUpdated;
        _notifyIcon.Visible = false;

        _dashboard.AllowTrueClose = true;
        _dashboard.Close();
        _dashboard.Dispose();

        _host.ShutdownAndRestore();
        _notifyIcon.Dispose();
        _activeTrayIcon.Dispose();

        ExitThread();
    }
}
