using System.Drawing;
using System.Windows.Forms;
using FreezeGuard.Core.Contracts;
using FreezeGuard.Engine;

namespace FreezeGuard.App.UI;

/// <summary>
/// Member 4: Always-on WinForms System Tray application context.
/// - Left-click tray icon -> opens compact TrayFlyoutForm.
/// - Double-click tray icon -> opens full Dashboard.
/// - Right-click -> quick context menu.
/// - Surfacing non-stealing ActionToastForm popups with 1-click Undo / Never Touch.
/// </summary>
internal sealed class TrayApplicationContext : ApplicationContext
{
    private readonly FreezeGuardHost _host;
    private readonly NotifyIcon _notifyIcon;
    private readonly MainDashboardForm _dashboard;
    private readonly TrayFlyoutForm _flyout;
    private ActionToastForm? _activeToast;

    private readonly ToolStripMenuItem _mnuStateHeader;
    private readonly ToolStripMenuItem _mnuPause;
    private readonly ToolStripMenuItem _mnuPause1h;
    private readonly ToolStripMenuItem _mnuDryRun;
    private readonly ToolStripMenuItem _mnuModeLight;
    private readonly ToolStripMenuItem _mnuModeBalanced;
    private readonly ToolStripMenuItem _mnuModeAggressive;

    private Color _currentIconColor = DarkTheme.Emerald;
    private bool _currentIconDryRun;
    private Icon _activeTrayIcon;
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

        _mnuPause = new ToolStripMenuItem("Pause Protection") { ForeColor = DarkTheme.TextPrimary };
        _mnuPause.Click += (_, _) => _host.SetPaused(!_host.IsPaused);

        _mnuPause1h = new ToolStripMenuItem("Pause for 1 Hour") { ForeColor = DarkTheme.TextPrimary };
        _mnuPause1h.Click += (_, _) => _host.PauseFor(TimeSpan.FromHours(1));

        _mnuDryRun = new ToolStripMenuItem("Dry-Run Mode (Log Only)") { ForeColor = DarkTheme.TextPrimary };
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
            _mnuPause1h,
            _mnuDryRun,
            mnuModes,
            new ToolStripSeparator(),
            mnuRestoreAll,
            mnuExit
        ]);

        _dashboard = new MainDashboardForm(_host, RequestFullExit);
        _flyout = new TrayFlyoutForm(_host, () => ShowDashboard());

        _notifyIcon = new NotifyIcon
        {
            Icon = _activeTrayIcon,
            Text = "FreezeGuard — Calm",
            ContextMenuStrip = menu,
            Visible = true
        };
        _notifyIcon.MouseClick += (_, e) =>
        {
            if (e.Button == MouseButtons.Left)
            {
                if (_flyout.Visible) _flyout.Hide();
                else _flyout.PositionNearTrayAndShow(_host.LatestState);
            }
        };
        _notifyIcon.DoubleClick += (_, _) => { _flyout.Hide(); ShowDashboard(); };

        _host.StateUpdated += OnHostStateUpdated;
        _host.ToastRequested += OnHostToastRequested;
        _host.Start();

        if (!startMinimizedToTray)
        {
            ShowDashboard();
        }
    }

    private void ShowDashboard(int? pageIndex = null)
    {
        if (_dashboard.IsDisposed) return;
        if (pageIndex.HasValue)
            _dashboard.SelectPage(pageIndex.Value);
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
            _ = _dashboard.Handle;

        try
        {
            _dashboard.BeginInvoke(() => UpdateTrayUiOnMainThread(state));
        }
        catch
        {
        }
    }

    private void OnHostToastRequested(ToastRequest request)
    {
        if (_exiting || _dashboard.IsDisposed) return;
        if (!_dashboard.IsHandleCreated)
            _ = _dashboard.Handle;

        try
        {
            _dashboard.BeginInvoke(() => ShowToastOnMainThread(request));
        }
        catch
        {
        }
    }

    private void ShowToastOnMainThread(ToastRequest request)
    {
        if (_exiting) return;
        if (_activeToast is { IsDisposed: false })
        {
            _activeToast.Close();
            _activeToast.Dispose();
        }

        _activeToast = new ActionToastForm(
            request,
            onUndo: r =>
            {
                _host.UndoAction(new ActionRecord(
                    Guid.NewGuid(), DateTimeOffset.UtcNow, ActionKind.ThrottleStage1, false,
                    r.Pid, r.ProcessStartTimeUtcTicks, r.ProcessName, "", "", "", "", true));
            },
            onNeverTouch: r =>
            {
                _host.NeverTouchApp(r.ProcessName);
                _host.UndoAction(new ActionRecord(
                    Guid.NewGuid(), DateTimeOffset.UtcNow, ActionKind.ThrottleStage1, false,
                    r.Pid, r.ProcessStartTimeUtcTicks, r.ProcessName, "", "", "", "", true));
            },
            onOpenHangDoctor: () => ShowDashboard(pageIndex: 2),
            onApproveHeadroom: () => _host.ApproveHeadroomForCurrentSaturator(),
            onEnableLiveProtection: () => _host.ApplyLearningDecision(enableLiveProtection: true),
            onOpenDashboard: () => ShowDashboard(pageIndex: 1));

        _activeToast.Show();
    }

    private void UpdateTrayUiOnMainThread(EngineTickState state)
    {
        if (_exiting) return;

        var snap = state.Snapshot;
        var cfg = state.Config;
        bool hasHangOrRescue = state.ActiveHangs.Count > 0 || state.SuspendedCount > 0;
        bool isLearning = state.Learning.State != LearningState.Off;
        var targetColor = DarkTheme.GetStateAccent(snap.EngineState, cfg.DryRun, hasHangOrRescue, isLearning);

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

        string tooltip = $"FreezeGuard [{snap.EngineState}] CPU {snap.TotalCpuPercent:F0}% | RAM {snap.AvailableRamPercent:F0}% | Active: {state.ActiveJournalEntries.Count}";
        _notifyIcon.Text = tooltip.Length <= 63 ? tooltip : tooltip[..63];

        _mnuStateHeader.Text = $"State: {snap.EngineState} • {state.Context.Label} ({state.ActiveJournalEntries.Count} modified)";
        _mnuPause.Checked = _host.IsPaused;
        _mnuDryRun.Checked = cfg.DryRun;
        _mnuModeLight.Checked = cfg.GlobalMode == GlobalGuardMode.Light;
        _mnuModeBalanced.Checked = cfg.GlobalMode == GlobalGuardMode.Balanced;
        _mnuModeAggressive.Checked = cfg.GlobalMode == GlobalGuardMode.Aggressive;

        if (_flyout.Visible)
            _flyout.RefreshFromState(state);
    }

    private void RequestFullExit()
    {
        if (_exiting) return;
        _exiting = true;

        _host.StateUpdated -= OnHostStateUpdated;
        _host.ToastRequested -= OnHostToastRequested;
        _notifyIcon.Visible = false;

        if (_activeToast is { IsDisposed: false })
        {
            _activeToast.Close();
            _activeToast.Dispose();
        }
        _flyout.Close();
        _flyout.Dispose();

        _dashboard.AllowTrueClose = true;
        _dashboard.Close();
        _dashboard.Dispose();

        _host.ShutdownAndRestore();
        _notifyIcon.Dispose();
        _activeTrayIcon.Dispose();

        ExitThread();
    }
}
