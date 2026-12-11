using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;
using FreezeGuard.Core.Configuration;
using FreezeGuard.Core.Contracts;
using FreezeGuard.Core.Services;
using FreezeGuard.Core.Storage;
using FreezeGuard.Engine;
using FreezeGuard.Engine.Mitigation;
using FreezeGuard.Engine.Native;
using FreezeGuard.Simulators;

namespace FreezeGuard.App.UI;

/// <summary>
/// Member 4: Modern Midnight-Indigo / Daylight Fluent Telemetry Dashboard with 6 integrated views:
/// 0) Live Monitor (Searchable Processes with OS Icons &amp; Guard Status Pills + Action Log with Dots, 1-Click Undo &amp; Footer Link),
/// 1) Impact &amp; Safety, 2) Hang Doctor &amp; Rescue, 3) Profiles &amp; Settings, 4) History &amp; Timeline, 5) Test Lab &amp; Benchmark.
/// </summary>
internal sealed class MainDashboardForm : Form
{
    private const int WM_HOTKEY = 0x0312;
    private const int PANIC_HOTKEY_ID = 0xF601;

    private readonly FreezeGuardHost _host;
    private readonly Action _requestFullExit;
    private readonly List<Process> _launchedTools = [];

    // Layout containers for dynamic Light/Dark theme re-styling
    private Panel _headerPanel = null!;
    private Panel _sidebarPanel = null!;
    private Panel _contentHost = null!;
    private Panel _panicCard = null!;
    private readonly List<GlassCardPanel> _glassCards = [];

    // Header controls
    private PillBadgeLabel _pillState = null!;
    private PillBadgeLabel _pillContext = null!;
    private ComboBox _cmbGlobalMode = null!;
    private CheckBox _chkPause = null!;
    private CheckBox _chkDryRun = null!;
    private CheckBox _chkFgBoost = null!;
    private PillButton _btnRestoreAll = null!;

    // Dynamic contextual banners
    private Panel _bannerLearning = null!;
    private Label _lblLearningText = null!;
    private PillButton _btnLearningEnable = null!;
    private PillButton _btnLearningDryRun = null!;
    private Panel _bannerHeadroom = null!;
    private Label _lblHeadroomText = null!;
    private Panel _bannerRescue = null!;
    private Label _lblRescueText = null!;

    // Sidebar navigation & pages
    private readonly PillButton[] _navButtons = new PillButton[6];
    private readonly Panel[] _pages = new Panel[6];
    private int _activePageIndex;
    private bool _suppressControlEvents;
    private bool _hotkeyRegistered;

    // Page 0: Live Monitor
    private SparklineMetricCard _cardCpu = null!;
    private SparklineMetricCard _cardRam = null!;
    private SparklineMetricCard _cardOvershoot = null!;
    private SparklineMetricCard _cardMitigations = null!;
    private SearchBoxControl _searchProcesses = null!;
    private DataGridView _gridProcesses = null!;
    private DataGridView _gridLiveActions = null!;
    private Panel _actionFooterPanel = null!;
    private Label _lblActionFooterCount = null!;
    private LinkLabel _lnkFullHistory = null!;
    private EngineTickState? _latestRenderedState;
    private IReadOnlyList<ProcessSample> _latestProcesses = [];

    // Page 1: Impact & Safety
    private Label _lblImpactHeadline = null!;
    private Label _lblImpactGridStats = null!;
    private PillButton _btnProvePc = null!;
    private DataGridView _gridSuggestions = null!;
    private Label _lblSafetyBadge = null!;
    private DataGridView _gridActiveMods = null!;
    private SearchBoxControl _searchProtected = null!;
    private ListBox _listProtectedCatalog = null!;

    // Page 2: Hang Doctor & Rescue
    private DataGridView _gridHangs = null!;
    private Label _lblHangBadge = null!;
    private Label _lblHangAdviceHeadline = null!;
    private Label _lblHangAdviceDetail = null!;
    private TextBox _txtHangEvidence = null!;
    private CheckedListBox _chkRescueCandidates = null!;
    private NumericUpDown _numRescueSeconds = null!;
    private readonly List<ProcessSample> _rescueCandidateBacking = [];
    private IReadOnlyList<HangDiagnosis> _latestHangs = [];

    // Page 3: Profiles & Settings
    private ComboBox _cmbRunningApps = null!;
    private ComboBox _cmbProfileChoice = null!;
    private DataGridView _gridProfiles = null!;
    private NumericUpDown _numCpuAlert = null!;
    private NumericUpDown _numRamAlert = null!;
    private NumericUpDown _numOvershootAlert = null!;
    private NumericUpDown _numSustainSec = null!;
    private NumericUpDown _numCalmRestoreSec = null!;
    private NumericUpDown _numHogCpuPct = null!;
    private CheckBox _chkAutoStart = null!;
    private CheckBox _chkAutoCrashRestart = null!;
    private CheckBox _chkAutoContext = null!;
    private CheckBox _chkPanicHotkey = null!;
    private CheckBox _chkToasts = null!;
    private CheckBox _chkQuietHours = null!;
    private CheckBox _chkLearningMode = null!;
    private CheckBox _chkLightTheme = null!;

    // Page 4: History & Timeline
    private Label _lblHistoryStats = null!;
    private ComboBox _cmbHistoryFilter = null!;
    private DataGridView _gridHistory = null!;

    // Page 5: Test Lab & Benchmark
    private NumericUpDown _numCpuBombThreads = null!;
    private NumericUpDown _numCpuBombSec = null!;
    private NumericUpDown _numMemBombMb = null!;
    private NumericUpDown _numMemBombSec = null!;
    private PillButton _btnRunBenchmark = null!;
    private TextBox _txtLabConsole = null!;

    public bool AllowTrueClose { get; set; }

    public MainDashboardForm(FreezeGuardHost host, Action requestFullExit)
    {
        _host = host;
        _requestFullExit = requestFullExit;

        DarkTheme.SetLightMode(_host.ConfigStore.Current.LightTheme);

        Text = "FreezeGuard — Windows Responsiveness Guardian";
        Size = new Size(1320, 845);
        MinimumSize = new Size(1120, 725);
        StartPosition = FormStartPosition.CenterScreen;
        BackColor = DarkTheme.BgCanvas;
        ForeColor = DarkTheme.TextPrimary;
        Font = DarkTheme.FontBody;
        KeyPreview = true;
        Icon = TrayIconFactory.CreateShieldTrayIcon(DarkTheme.Emerald, isDryRun: false);

        DarkTheme.EnableDoubleBuffering(this);
        InitializeLayout();

        KeyDown += OnDashboardKeyDown;

        _host.StateUpdated += OnHostStateUpdated;
        _host.ActionLogged += OnHostActionLogged;
        _host.ConfigStore.ConfigChanged += _ => BeginInvokeSafe(() =>
        {
            ApplyThemePreference(_host.ConfigStore.Current.LightTheme);
            SyncControlsFromConfig();
            UpdatePanicHotkeyRegistration();
        });

        SyncControlsFromConfig();
        LoadInitialHistoryIntoFeed();
        SelectPage(0);
    }

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        DarkTheme.ApplyNativeDarkTitleBar(Handle, !DarkTheme.IsLight);
        UpdatePanicHotkeyRegistration();
    }

    protected override void OnHandleDestroyed(EventArgs e)
    {
        if (_hotkeyRegistered)
        {
            Win32Helpers.UnregisterPanicHotkey(Handle, PANIC_HOTKEY_ID);
            _hotkeyRegistered = false;
        }
        base.OnHandleDestroyed(e);
    }

    protected override void WndProc(ref Message m)
    {
        if (m.Msg == WM_HOTKEY && m.WParam.ToInt32() == PANIC_HOTKEY_ID)
        {
            _host.PanicRestoreAndPause("Global Panic Hotkey (Ctrl+Alt+Shift+F)");
            return;
        }
        base.WndProc(ref m);
    }

    protected override void OnFormClosing(FormClosingEventArgs e)
    {
        if (!AllowTrueClose && e.CloseReason == CloseReason.UserClosing)
        {
            e.Cancel = true;
            Hide();
            return;
        }

        _host.StateUpdated -= OnHostStateUpdated;
        _host.ActionLogged -= OnHostActionLogged;
        StopAllLaunchedSimulators();
        base.OnFormClosing(e);
    }

    private void OnDashboardKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Control && e.KeyCode >= Keys.D1 && e.KeyCode <= Keys.D6)
        {
            SelectPage(e.KeyCode - Keys.D1);
            e.Handled = true;
        }
        else if (e.Control && e.KeyCode == Keys.R)
        {
            _host.RestoreAllNow("Keyboard shortcut Ctrl+R");
            e.Handled = true;
        }
        else if (e.Control && e.KeyCode == Keys.P)
        {
            _host.SetPaused(!_host.IsPaused);
            e.Handled = true;
        }
        else if (e.KeyCode == Keys.F5 && _host.LatestState is not null)
        {
            RenderTickState(_host.LatestState);
            e.Handled = true;
        }
    }

    private void UpdatePanicHotkeyRegistration()
    {
        if (!IsHandleCreated) return;
        bool shouldEnable = _host.ConfigStore.Current.PanicHotkeyEnabled;
        if (shouldEnable && !_hotkeyRegistered)
            _hotkeyRegistered = Win32Helpers.RegisterPanicHotkey(Handle, PANIC_HOTKEY_ID);
        else if (!shouldEnable && _hotkeyRegistered)
        {
            Win32Helpers.UnregisterPanicHotkey(Handle, PANIC_HOTKEY_ID);
            _hotkeyRegistered = false;
        }
    }

    private void InitializeLayout()
    {
        // 1. Top Command Header with Brand Emblem + Status Pills + Controls
        _headerPanel = new Panel
        {
            Dock = DockStyle.Top,
            Height = 68,
            BackColor = DarkTheme.BgHeader,
            Padding = new Padding(16, 10, 18, 10)
        };
        DarkTheme.EnableDoubleBuffering(_headerPanel);
        _headerPanel.Paint += (_, e) => PaintHeaderBackground(e.Graphics, _headerPanel.ClientRectangle);

        var brandPanel = new Panel
        {
            Location = new Point(16, 10),
            Size = new Size(270, 48),
            BackColor = Color.Transparent
        };
        brandPanel.Paint += (_, e) =>
        {
            var g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            VectorIcons.DrawBrandLogo(g, new Rectangle(2, 4, 38, 40));

            TextRenderer.DrawText(g, "Freeze", DarkTheme.FontTitle, new Point(46, 3), DarkTheme.TextPrimary, TextFormatFlags.NoPrefix);
            var wFreeze = TextRenderer.MeasureText("Freeze", DarkTheme.FontTitle, Size.Empty, TextFormatFlags.NoPadding).Width;
            TextRenderer.DrawText(g, "Guard", DarkTheme.FontTitle, new Point(46 + wFreeze - 1, 3), DarkTheme.BlueGlow, TextFormatFlags.NoPrefix);
            TextRenderer.DrawText(g, "Keep your system smooth & responsive", DarkTheme.FontSmall, new Point(47, 29), DarkTheme.TextMuted, TextFormatFlags.NoPrefix);
        };

        _pillState = new PillBadgeLabel("CALM • 2000ms", width: 168, height: 32) { Location = new Point(292, 18) };
        _pillContext = new PillBadgeLabel("Context: Work", width: 126, height: 32)
        {
            Location = new Point(468, 18),
            ShowDot = false,
            Font = DarkTheme.FontBody
        };
        _pillContext.UpdateBadge("Context: Work", DarkTheme.SkyCyan, showDot: false, customFill: DarkTheme.BgCardElevated);

        var headerRight = new FlowLayoutPanel
        {
            Dock = DockStyle.Right,
            AutoSize = true,
            FlowDirection = FlowDirection.LeftToRight,
            WrapContents = false,
            Padding = new Padding(0, 7, 0, 0),
            BackColor = Color.Transparent
        };

        var lblMode = new Label
        {
            Text = "Mode:",
            ForeColor = DarkTheme.TextSecondary,
            Tag = "secondary",
            AutoSize = true,
            Margin = new Padding(4, 8, 4, 0)
        };

        _cmbGlobalMode = new ComboBox
        {
            DropDownStyle = ComboBoxStyle.DropDownList,
            Width = 104,
            Margin = new Padding(0, 4, 10, 0)
        };
        _cmbGlobalMode.Items.AddRange(["Light", "Balanced", "Aggressive"]);
        DarkTheme.StyleComboBox(_cmbGlobalMode);
        _cmbGlobalMode.SelectedIndexChanged += (_, _) =>
        {
            if (_suppressControlEvents || _cmbGlobalMode.SelectedIndex < 0) return;
            _host.SetGlobalMode((GlobalGuardMode)_cmbGlobalMode.SelectedIndex);
        };

        _chkPause = CreateHeaderCheck("Pause");
        _chkPause.CheckedChanged += (_, _) => { if (!_suppressControlEvents) _host.SetPaused(_chkPause.Checked); };

        _chkDryRun = CreateHeaderCheck("Dry-Run");
        _chkDryRun.CheckedChanged += (_, _) => { if (!_suppressControlEvents) _host.SetDryRun(_chkDryRun.Checked); };

        _chkFgBoost = CreateHeaderCheck("FG Boost");
        _chkFgBoost.CheckedChanged += (_, _) => { if (!_suppressControlEvents) _host.SetForegroundBoost(_chkFgBoost.Checked); };

        _btnRestoreAll = new PillButton("Restore All (0)", width: 144, height: 34)
        {
            Glyph = AppGlyph.RestoreUndo,
            Margin = new Padding(10, 0, 0, 0)
        };
        _btnRestoreAll.SetGradientStyle(DarkTheme.BgCardElevated, DarkTheme.BgCard, DarkTheme.BorderSubtle, DarkTheme.TextPrimary);
        _btnRestoreAll.Click += (_, _) => _host.RestoreAllNow("User clicked Restore All in Dashboard");

        headerRight.Controls.AddRange([lblMode, _cmbGlobalMode, _chkPause, _chkDryRun, _chkFgBoost, _btnRestoreAll]);
        _headerPanel.Controls.AddRange([headerRight, brandPanel, _pillState, _pillContext]);

        // 2. Dynamic Learning Mode Banner
        _bannerLearning = new Panel
        {
            Dock = DockStyle.Top,
            Height = 44,
            BackColor = Color.FromArgb(19, 43, 76),
            Visible = false,
            Padding = new Padding(18, 6, 18, 6)
        };
        _lblLearningText = new Label
        {
            Text = "Learning Mode (48h left) — Simulating only so you can preview decisions first.",
            ForeColor = Color.FromArgb(224, 242, 254),
            Tag = "semantic",
            Font = DarkTheme.FontBodyBold,
            AutoSize = true,
            Location = new Point(18, 13)
        };
        _btnLearningEnable = DarkTheme.CreateButton("Switch to Live Now", DarkTheme.Emerald, 168, 30);
        _btnLearningEnable.Dock = DockStyle.Right;
        _btnLearningEnable.Click += (_, _) => _host.ApplyLearningDecision(enableLiveProtection: true);

        _btnLearningDryRun = DarkTheme.CreateButton("Stay in Dry-Run", Color.FromArgb(51, 65, 85), 130, 30);
        _btnLearningDryRun.Dock = DockStyle.Right;
        _btnLearningDryRun.Click += (_, _) => _host.ApplyLearningDecision(enableLiveProtection: false);

        _bannerLearning.Controls.AddRange([_lblLearningText, _btnLearningDryRun, _btnLearningEnable]);

        // 3. Dynamic Headroom Banner
        _bannerHeadroom = new Panel
        {
            Dock = DockStyle.Top,
            Height = 44,
            BackColor = Color.FromArgb(62, 42, 14),
            Visible = false,
            Padding = new Padding(18, 6, 18, 6)
        };
        _lblHeadroomText = new Label
        {
            Text = "Active foreground app is saturating CPU. Leave 1 logical core free for Windows?",
            ForeColor = Color.FromArgb(254, 243, 199),
            Tag = "semantic",
            Font = DarkTheme.FontBodyBold,
            AutoSize = true,
            Location = new Point(18, 13)
        };
        var btnApproveHeadroom = DarkTheme.CreateButton("Leave 1 Core Free", DarkTheme.Amber, 150, 30);
        btnApproveHeadroom.Dock = DockStyle.Right;
        btnApproveHeadroom.Click += (_, _) => { _host.ApproveHeadroomForCurrentSaturator(); _bannerHeadroom.Visible = false; };

        var btnDismissHeadroom = DarkTheme.CreateButton("Dismiss", Color.FromArgb(71, 85, 105), 90, 30);
        btnDismissHeadroom.Dock = DockStyle.Right;
        btnDismissHeadroom.Click += (_, _) => { _host.DismissHeadroomForCurrentSaturator(); _bannerHeadroom.Visible = false; };

        _bannerHeadroom.Controls.AddRange([_lblHeadroomText, btnDismissHeadroom, btnApproveHeadroom]);

        // 4. Dynamic Rescue Countdown Banner
        _bannerRescue = new Panel
        {
            Dock = DockStyle.Top,
            Height = 44,
            BackColor = Color.FromArgb(69, 18, 24),
            Visible = false,
            Padding = new Padding(18, 6, 18, 6)
        };
        _lblRescueText = new Label
        {
            Text = "RESCUE ACTIVE: 1 background hog suspended — Auto-resuming in 30.0s",
            ForeColor = Color.FromArgb(254, 226, 226),
            Tag = "semantic",
            Font = DarkTheme.FontBodyBold,
            AutoSize = true,
            Location = new Point(18, 13)
        };
        var btnResumeNow = DarkTheme.CreateButton("Resume Immediately", DarkTheme.CoralRed, 175, 30);
        btnResumeNow.Dock = DockStyle.Right;
        btnResumeNow.Click += (_, _) => _host.ResumeRescueNow();
        _bannerRescue.Controls.AddRange([_lblRescueText, btnResumeNow]);

        // 5. Left Navigation Sidebar
        _sidebarPanel = new Panel
        {
            Dock = DockStyle.Left,
            Width = 225,
            BackColor = DarkTheme.BgSidebar,
            Padding = new Padding(12, 16, 12, 16)
        };
        DarkTheme.EnableDoubleBuffering(_sidebarPanel);
        _sidebarPanel.Paint += (_, e) => PaintSidebarBackground(e.Graphics, _sidebarPanel.ClientRectangle);

        (string Title, AppGlyph Glyph)[] navItems =
        [
            ("Live Monitor", AppGlyph.Pulse),
            ("Impact & Safety", AppGlyph.ShieldCheck),
            ("Hang Doctor & Rescue", AppGlyph.HangMedical),
            ("Profiles & Settings", AppGlyph.Gear),
            ("History & Timeline", AppGlyph.HistoryClock),
            ("Test Lab & Benchmark", AppGlyph.TestFlask)
        ];

        for (int i = 0; i < navItems.Length; i++)
        {
            int pageIdx = i;
            var btn = new PillButton(navItems[i].Title, width: 198, height: 40)
            {
                Location = new Point(13, 14 + i * 46),
                Glyph = navItems[i].Glyph,
                IsLeftAligned = true,
                CornerRadius = 10,
                TabIndex = i
            };
            btn.Click += (_, _) => SelectPage(pageIdx);
            _navButtons[i] = btn;
            _sidebarPanel.Controls.Add(btn);
        }

        // Bottom Sidebar: Panic Stop Card + Hide to Tray + Exit & Restore All
        _panicCard = new Panel
        {
            Anchor = AnchorStyles.Bottom | AnchorStyles.Left,
            Location = new Point(13, _sidebarPanel.Height - 172),
            Size = new Size(198, 68),
            BackColor = Color.Transparent
        };
        _panicCard.Paint += (_, e) => PaintPanicCard(e.Graphics, _panicCard.ClientRectangle);

        var btnMinimizeTray = new PillButton("Hide to Tray", width: 198, height: 38)
        {
            Anchor = AnchorStyles.Bottom | AnchorStyles.Left,
            Location = new Point(13, _sidebarPanel.Height - 94),
            Glyph = AppGlyph.Minimize,
            CornerRadius = 10
        };
        btnMinimizeTray.SetGradientStyle(DarkTheme.BgCardElevated, DarkTheme.BgCard, DarkTheme.BorderSubtle, DarkTheme.TextPrimary);
        btnMinimizeTray.Click += (_, _) => Hide();

        var btnExitRestore = new PillButton("Exit & Restore All", width: 198, height: 38)
        {
            Anchor = AnchorStyles.Bottom | AnchorStyles.Left,
            Location = new Point(13, _sidebarPanel.Height - 48),
            Glyph = AppGlyph.ExitDoor,
            CornerRadius = 10
        };
        btnExitRestore.SetGradientStyle(
            Color.FromArgb(135, 29, 36),
            Color.FromArgb(95, 19, 25),
            Color.FromArgb(220, 68, 68),
            Color.White);
        btnExitRestore.Click += (_, _) => _requestFullExit();

        _sidebarPanel.Controls.AddRange([_panicCard, btnMinimizeTray, btnExitRestore]);

        // 6. Main Gradient Content Host
        _contentHost = new Panel
        {
            Dock = DockStyle.Fill,
            BackColor = DarkTheme.BgCanvas,
            Padding = new Padding(14)
        };
        DarkTheme.EnableDoubleBuffering(_contentHost);
        _contentHost.Paint += (_, e) => PaintCanvasGradient(e.Graphics, _contentHost.ClientRectangle);

        _pages[0] = BuildLiveMonitorPage();
        _pages[1] = BuildImpactAndSafetyPage();
        _pages[2] = BuildHangDoctorPage();
        _pages[3] = BuildProfilesAndSettingsPage();
        _pages[4] = BuildHistoryPage();
        _pages[5] = BuildTestLabPage();

        foreach (var page in _pages)
        {
            page.Dock = DockStyle.Fill;
            page.Visible = false;
            page.Paint += (_, e) => PaintCanvasGradient(e.Graphics, page.ClientRectangle);
            _contentHost.Controls.Add(page);
        }

        Controls.Add(_contentHost);
        Controls.Add(_sidebarPanel);
        Controls.Add(_bannerRescue);
        Controls.Add(_bannerHeadroom);
        Controls.Add(_bannerLearning);
        Controls.Add(_headerPanel);

        DisableMnemonicsRecursive(this);
    }

    private Panel BuildLiveMonitorPage()
    {
        var page = new Panel { BackColor = DarkTheme.BgCanvas };
        DarkTheme.EnableDoubleBuffering(page);

        var cardsRow = new TableLayoutPanel
        {
            Dock = DockStyle.Top,
            Height = 142,
            ColumnCount = 4,
            RowCount = 1,
            BackColor = Color.Transparent
        };
        for (int c = 0; c < 4; c++)
            cardsRow.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 25f));

        _cardCpu = new SparklineMetricCard { Dock = DockStyle.Fill, MetricTitle = "TOTAL CPU LOAD", CardGlyph = AppGlyph.CpuChip, AccentColor = DarkTheme.BlueGlow, MaxScaleValue = 100.0, ThresholdLineValue = 85.0 };
        _cardRam = new SparklineMetricCard { Dock = DockStyle.Fill, MetricTitle = "AVAILABLE PHYSICAL RAM", CardGlyph = AppGlyph.RamModule, AccentColor = DarkTheme.Emerald, MaxScaleValue = 100.0, ThresholdLineValue = 15.0 };
        _cardOvershoot = new SparklineMetricCard { Dock = DockStyle.Fill, MetricTitle = "SCHEDULER OVERSHOOT", CardGlyph = AppGlyph.Stopwatch, AccentColor = DarkTheme.Indigo, AutoScaleMax = true, ThresholdLineValue = 50.0 };
        _cardMitigations = new SparklineMetricCard { Dock = DockStyle.Fill, MetricTitle = "ACTIVE MITIGATIONS", CardGlyph = AppGlyph.ShieldCheck, AccentColor = DarkTheme.Emerald, AutoScaleMax = true };

        cardsRow.Controls.Add(_cardCpu, 0, 0);
        cardsRow.Controls.Add(_cardRam, 1, 0);
        cardsRow.Controls.Add(_cardOvershoot, 2, 0);
        cardsRow.Controls.Add(_cardMitigations, 3, 0);

        var split = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 2,
            RowCount = 1,
            BackColor = Color.Transparent,
            Padding = new Padding(0, 6, 0, 0)
        };
        split.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 54f));
        split.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 46f));

        // Left Glass Card: Top Active Processes with Search & Custom Icons / Status Pills
        var leftCard = CreateGlassCard("Top Active Processes", AppGlyph.ProcessList, "(Right-click for profile)", DarkTheme.BlueGlow);
        _searchProcesses = new SearchBoxControl("Search processes...", width: 186, height: 28) { Margin = new Padding(0, 1, 0, 0) };
        _searchProcesses.InnerBox.TextChanged += (_, _) => UpdateProcessesGrid(_latestProcesses);
        leftCard.HeaderRightFlow.Controls.Add(_searchProcesses);

        _gridProcesses = DarkTheme.CreateDarkGrid();
        _gridProcesses.Columns.Add(new DataGridViewTextBoxColumn { Name = "Pid", HeaderText = "PID", FillWeight = 12 });
        _gridProcesses.Columns.Add(new DataGridViewTextBoxColumn { Name = "Name", HeaderText = "Process", FillWeight = 31 });
        _gridProcesses.Columns.Add(new DataGridViewTextBoxColumn { Name = "State", HeaderText = "Guard Status", FillWeight = 28 });
        _gridProcesses.Columns.Add(new DataGridViewTextBoxColumn { Name = "Cpu", HeaderText = "CPU %", FillWeight = 13 });
        _gridProcesses.Columns.Add(new DataGridViewTextBoxColumn { Name = "Ram", HeaderText = "RAM (MB)", FillWeight = 16 });
        _gridProcesses.CellPainting += OnProcessesGridCellPainting;

        var procMenu = new ContextMenuStrip { BackColor = DarkTheme.BgCardElevated, ForeColor = DarkTheme.TextPrimary };
        foreach (var mode in Enum.GetValues<AppProfileMode>())
        {
            var captured = mode;
            var item = new ToolStripMenuItem($"Set Profile: {captured}") { ForeColor = DarkTheme.TextPrimary };
            item.Click += (_, _) =>
            {
                if (_gridProcesses.SelectedRows.Count == 0) return;
                if (_gridProcesses.SelectedRows[0].Tag is ProcessSample ps)
                {
                    string key = string.IsNullOrEmpty(ps.ToolTag) ? ps.Identity.Name : ps.ToolTag!;
                    _host.SetAppProfile(key, captured);
                }
            };
            procMenu.Items.Add(item);
        }
        _gridProcesses.ContextMenuStrip = procMenu;
        leftCard.BodyPanel.Controls.Add(_gridProcesses);

        // Right Glass Card: Live Guardian Action Log with Header Action Pills & Footer Link
        var rightCard = CreateGlassCard("Live Guardian Action Log", AppGlyph.BarChart, null, DarkTheme.SkyCyan);

        var btnUndoSelected = new PillButton("Undo Selected", width: 102, height: 28) { CornerRadius = 8, Font = DarkTheme.FontSmall, Margin = new Padding(0, 1, 5, 0) };
        btnUndoSelected.SetGradientStyle(Color.FromArgb(79, 70, 229), Color.FromArgb(67, 56, 202), Color.FromArgb(129, 140, 248));
        btnUndoSelected.Click += (_, _) => UndoSelectedLiveAction();

        var btnNeverSelected = new PillButton("Never Touch App", width: 118, height: 28) { CornerRadius = 8, Font = DarkTheme.FontSmall, Margin = new Padding(0, 1, 0, 0) };
        btnNeverSelected.SetGradientStyle(DarkTheme.BgCardElevated, DarkTheme.BgCard, DarkTheme.BorderSubtle, DarkTheme.TextPrimary);
        btnNeverSelected.Click += (_, _) => NeverTouchSelectedLiveAction();

        rightCard.HeaderRightFlow.Controls.AddRange([btnUndoSelected, btnNeverSelected]);

        _gridLiveActions = DarkTheme.CreateDarkGrid();
        _gridLiveActions.Columns.Add(new DataGridViewTextBoxColumn { Name = "Time", HeaderText = "Time", FillWeight = 20 });
        _gridLiveActions.Columns.Add(new DataGridViewTextBoxColumn { Name = "Action", HeaderText = "Action", FillWeight = 40 });
        _gridLiveActions.Columns.Add(new DataGridViewTextBoxColumn { Name = "Reason", HeaderText = "Reason & Evidence", FillWeight = 40 });
        _gridLiveActions.CellPainting += OnActionsGridCellPainting;

        _actionFooterPanel = new Panel
        {
            Dock = DockStyle.Bottom,
            Height = 30,
            BackColor = DarkTheme.BgCard,
            Tag = "card",
            Padding = new Padding(6, 5, 6, 0)
        };
        _lblActionFooterCount = new Label
        {
            Text = "Showing latest 0 actions",
            Font = DarkTheme.FontSmall,
            ForeColor = DarkTheme.TextMuted,
            Tag = "secondary",
            AutoSize = true,
            Location = new Point(4, 7)
        };
        _lnkFullHistory = new LinkLabel
        {
            Text = "View Full History →",
            Font = DarkTheme.FontSmall,
            LinkColor = DarkTheme.SkyCyan,
            ActiveLinkColor = DarkTheme.TextPrimary,
            LinkBehavior = LinkBehavior.HoverUnderline,
            AutoSize = true,
            Dock = DockStyle.Right,
            Padding = new Padding(0, 3, 2, 0)
        };
        _lnkFullHistory.Click += (_, _) => SelectPage(4);
        _actionFooterPanel.Controls.AddRange([_lnkFullHistory, _lblActionFooterCount]);

        rightCard.BodyPanel.Controls.Add(_gridLiveActions);
        rightCard.BodyPanel.Controls.Add(_actionFooterPanel);

        split.Controls.Add(leftCard, 0, 0);
        split.Controls.Add(rightCard, 1, 0);

        page.Controls.Add(split);
        page.Controls.Add(cardsRow);
        return page;
    }

    private Panel BuildImpactAndSafetyPage()
    {
        var page = new Panel { BackColor = DarkTheme.BgCanvas };
        DarkTheme.EnableDoubleBuffering(page);
        var split = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 2, BackColor = Color.Transparent };
        split.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50f));
        split.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50f));
        split.RowStyles.Add(new RowStyle(SizeType.Percent, 50f));
        split.RowStyles.Add(new RowStyle(SizeType.Percent, 50f));

        // Top-Left: Impact Receipt + Prove It On My PC
        var impactCard = CreateGlassCard("7-Day Impact Receipt", AppGlyph.BarChart, "(Empirically measured)", DarkTheme.Emerald);
        _lblImpactHeadline = new Label
        {
            Dock = DockStyle.Top,
            Height = 46,
            Font = DarkTheme.FontSection,
            ForeColor = DarkTheme.Emerald,
            Tag = "semantic",
            AutoEllipsis = true,
            Text = "Everything has stayed smooth — 0 overload episodes recorded yet."
        };
        _lblImpactGridStats = new Label
        {
            Dock = DockStyle.Fill,
            Font = DarkTheme.FontMono,
            ForeColor = DarkTheme.TextPrimary,
            Text = "Loading impact metrics..."
        };
        var impactBtnBar = new FlowLayoutPanel { Dock = DockStyle.Bottom, Height = 40, BackColor = Color.Transparent };
        _btnProvePc = new PillButton("Prove It On My PC (Quick Test)", 240, 32) { Glyph = AppGlyph.Bolt };
        _btnProvePc.SetGradientStyle(DarkTheme.Indigo, Color.FromArgb(67, 56, 202), Color.FromArgb(129, 140, 248));
        _btnProvePc.Click += async (_, _) => await RunQuickSelfVerifyAsync();
        impactBtnBar.Controls.Add(_btnProvePc);

        impactCard.BodyPanel.Controls.Add(_lblImpactGridStats);
        impactCard.BodyPanel.Controls.Add(_lblImpactHeadline);
        impactCard.BodyPanel.Controls.Add(impactBtnBar);

        // Top-Right: Smart Profile Suggestions
        var suggCard = CreateGlassCard("Smart Profile Suggestions", AppGlyph.Star, "(Learned from history)", DarkTheme.Amber);
        _gridSuggestions = DarkTheme.CreateDarkGrid();
        _gridSuggestions.Columns.Add(new DataGridViewTextBoxColumn { Name = "App", HeaderText = "Application", FillWeight = 24 });
        _gridSuggestions.Columns.Add(new DataGridViewTextBoxColumn { Name = "Suggest", HeaderText = "Suggest", FillWeight = 16 });
        _gridSuggestions.Columns.Add(new DataGridViewTextBoxColumn { Name = "Why", HeaderText = "Reason", FillWeight = 60 });

        var suggBtns = new FlowLayoutPanel { Dock = DockStyle.Bottom, Height = 40, Padding = new Padding(0, 4, 0, 0), BackColor = Color.Transparent };
        var btnApplySugg = DarkTheme.CreateButton("Apply Selected Suggestion", DarkTheme.Emerald, 210, 32, AppGlyph.ShieldCheck);
        btnApplySugg.Click += (_, _) =>
        {
            if (_gridSuggestions.SelectedRows.Count == 0) return;
            if (_gridSuggestions.SelectedRows[0].Tag is ProfileSuggestion sug)
            {
                _host.SetAppProfile(sug.AppName, sug.Suggested);
                RefreshImpactAndSafetyView();
            }
        };
        suggBtns.Controls.Add(btnApplySugg);
        suggCard.BodyPanel.Controls.Add(_gridSuggestions);
        suggCard.BodyPanel.Controls.Add(suggBtns);

        // Bottom-Left: Safety Shield & Currently Modified Processes
        var activeCard = CreateGlassCard("Safety Shield — Currently Modified", AppGlyph.ShieldCheck, "(100% reversible)", DarkTheme.Emerald);
        _lblSafetyBadge = new Label
        {
            Dock = DockStyle.Top,
            Height = 26,
            Font = DarkTheme.FontBodyBold,
            ForeColor = DarkTheme.Emerald,
            Tag = "semantic",
            AutoEllipsis = true,
            Text = "● USER-MODE ONLY • 100% REVERSIBLE • JOURNAL CLEAN (0 ACTIVE)"
        };
        _gridActiveMods = DarkTheme.CreateDarkGrid();
        _gridActiveMods.Columns.Add(new DataGridViewTextBoxColumn { Name = "Pid", HeaderText = "PID", FillWeight = 14 });
        _gridActiveMods.Columns.Add(new DataGridViewTextBoxColumn { Name = "Name", HeaderText = "Process", FillWeight = 26 });
        _gridActiveMods.Columns.Add(new DataGridViewTextBoxColumn { Name = "Baseline", HeaderText = "Saved Baseline", FillWeight = 30 });
        _gridActiveMods.Columns.Add(new DataGridViewTextBoxColumn { Name = "Current", HeaderText = "Applied Change", FillWeight = 30 });

        var activeBtns = new FlowLayoutPanel { Dock = DockStyle.Bottom, Height = 40, Padding = new Padding(0, 4, 0, 0), BackColor = Color.Transparent };
        var btnRestoreSingleMod = DarkTheme.CreateButton("Restore Selected Process", DarkTheme.Indigo, 200, 32, AppGlyph.RestoreUndo);
        btnRestoreSingleMod.Click += (_, _) =>
        {
            if (_gridActiveMods.SelectedRows.Count == 0) return;
            if (_gridActiveMods.SelectedRows[0].Tag is JournalEntry je)
            {
                _host.Restorer.RestoreSingle(je.Pid, je.StartTimeUtcTicks, "User restored from Safety Shield");
                RefreshImpactAndSafetyView();
            }
        };
        activeBtns.Controls.Add(btnRestoreSingleMod);
        activeCard.BodyPanel.Controls.Add(_gridActiveMods);
        activeCard.BodyPanel.Controls.Add(_lblSafetyBadge);
        activeCard.BodyPanel.Controls.Add(activeBtns);

        // Bottom-Right: Protected Processes Catalog
        var protCard = CreateGlassCard("Never-Touch Protected Catalog", AppGlyph.ShieldSolid, "(OS & Ignores)", DarkTheme.SkyCyan);
        _searchProtected = new SearchBoxControl("Filter protected...", width: 170, height: 28) { Margin = new Padding(0, 1, 0, 0) };
        _searchProtected.InnerBox.TextChanged += (_, _) => RefreshProtectedCatalog();
        protCard.HeaderRightFlow.Controls.Add(_searchProtected);

        _listProtectedCatalog = new ListBox
        {
            Dock = DockStyle.Fill,
            BackColor = DarkTheme.BgInput,
            ForeColor = DarkTheme.TextSecondary,
            BorderStyle = BorderStyle.FixedSingle,
            Font = DarkTheme.FontMono
        };
        protCard.BodyPanel.Controls.Add(_listProtectedCatalog);

        split.Controls.Add(impactCard, 0, 0);
        split.Controls.Add(suggCard, 1, 0);
        split.Controls.Add(activeCard, 0, 1);
        split.Controls.Add(protCard, 1, 1);

        page.Controls.Add(split);
        RefreshProtectedCatalog();
        return page;
    }

    private Panel BuildHangDoctorPage()
    {
        var page = new Panel { BackColor = DarkTheme.BgCanvas };
        DarkTheme.EnableDoubleBuffering(page);

        var layout = new TableLayoutPanel { Dock = DockStyle.Fill, RowCount = 2, ColumnCount = 2, BackColor = Color.Transparent };
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 43f));
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 57f));
        layout.RowStyles.Add(new RowStyle(SizeType.Percent, 60f));
        layout.RowStyles.Add(new RowStyle(SizeType.Percent, 40f));

        // Top-Left: Detected "Not Responding" Windows
        var hangsCard = CreateGlassCard("Detected 'Not Responding' Windows", AppGlyph.HangMedical, null, DarkTheme.CoralRed);
        _gridHangs = DarkTheme.CreateDarkGrid();
        _gridHangs.Columns.Add(new DataGridViewTextBoxColumn { Name = "Pid", HeaderText = "PID", FillWeight = 16 });
        _gridHangs.Columns.Add(new DataGridViewTextBoxColumn { Name = "Title", HeaderText = "Hung Window", FillWeight = 48 });
        _gridHangs.Columns.Add(new DataGridViewTextBoxColumn { Name = "Label", HeaderText = "Diagnosis", FillWeight = 36 });
        _gridHangs.SelectionChanged += (_, _) => RenderSelectedHangEvidence();
        hangsCard.BodyPanel.Controls.Add(_gridHangs);

        // Top-Right: Plain-English Advice + WCT Trace
        var evCard = CreateGlassCard("Plain-English Advice & Wait Chain Traversal", AppGlyph.Pulse, null, DarkTheme.Amber);
        var btnCopyReport = DarkTheme.CreateButton("Copy WCT Report", Color.FromArgb(51, 65, 85), 148, 28);
        btnCopyReport.Click += (_, _) => CopySelectedHangReport();
        evCard.HeaderRightFlow.Controls.Add(btnCopyReport);

        _lblHangBadge = new Label
        {
            Dock = DockStyle.Top,
            Height = 26,
            Text = "No hung windows currently detected — Desktop message pumps healthy",
            Font = DarkTheme.FontSection,
            ForeColor = DarkTheme.Emerald,
            Tag = "semantic",
            AutoEllipsis = true
        };

        var adviceBox = new Panel
        {
            Dock = DockStyle.Top,
            Height = 68,
            BackColor = DarkTheme.BgInput,
            Tag = "input",
            Padding = new Padding(10, 6, 10, 6)
        };
        _lblHangAdviceHeadline = new Label
        {
            Dock = DockStyle.Top,
            Height = 20,
            Font = DarkTheme.FontBodyBold,
            ForeColor = DarkTheme.TextPrimary,
            AutoEllipsis = true,
            Text = "Everything is responsive."
        };
        _lblHangAdviceDetail = new Label
        {
            Dock = DockStyle.Fill,
            Font = DarkTheme.FontSmall,
            ForeColor = DarkTheme.TextSecondary,
            Tag = "secondary",
            Text = "Tip: Open 'Test Lab & Benchmark' to launch HangSim or DeadlockSim and inspect a real Win32 hang & WCT cycle."
        };
        adviceBox.Controls.Add(_lblHangAdviceDetail);
        adviceBox.Controls.Add(_lblHangAdviceHeadline);

        _txtHangEvidence = new TextBox
        {
            Dock = DockStyle.Fill,
            Multiline = true,
            ReadOnly = true,
            ScrollBars = ScrollBars.Vertical,
            BackColor = DarkTheme.BgInput,
            ForeColor = DarkTheme.TextPrimary,
            BorderStyle = BorderStyle.FixedSingle,
            Font = DarkTheme.FontMono,
            Text = "Wait Chain Traversal evidence will appear here whenever a window stops pumping messages."
        };
        evCard.BodyPanel.Controls.Add(_txtHangEvidence);
        evCard.BodyPanel.Controls.Add(adviceBox);
        evCard.BodyPanel.Controls.Add(_lblHangBadge);

        // Bottom: User-Approved Rescue Panel
        var rescueCard = CreateGlassCard("Rescue Button — User-Approved Temporary Hog Suspension", AppGlyph.Bolt, "(<= 30s max, auto-resume)", DarkTheme.CoralRed);
        layout.SetColumnSpan(rescueCard, 2);

        var rescueSplit = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 1, BackColor = DarkTheme.BgCard, Tag = "card" };
        rescueSplit.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 64f));
        rescueSplit.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 36f));

        _chkRescueCandidates = new CheckedListBox
        {
            Dock = DockStyle.Fill,
            BackColor = DarkTheme.BgInput,
            ForeColor = DarkTheme.TextPrimary,
            BorderStyle = BorderStyle.FixedSingle,
            CheckOnClick = true,
            Font = DarkTheme.FontMono
        };

        var rescueActionsPanel = new FlowLayoutPanel
        {
            Dock = DockStyle.Fill,
            FlowDirection = FlowDirection.TopDown,
            WrapContents = false,
            BackColor = DarkTheme.BgCard,
            Padding = new Padding(12, 2, 4, 2)
        };

        var lblRescueNote = new Label
        {
            Text = "Protected & foreground apps excluded. Journaled ahead; auto-resumes <= 30s (even if killed).",
            Size = new Size(340, 36),
            ForeColor = DarkTheme.TextSecondary,
            Tag = "secondary",
            Font = DarkTheme.FontSmall
        };

        var durationFlow = new FlowLayoutPanel { AutoSize = true, FlowDirection = FlowDirection.LeftToRight, WrapContents = false, BackColor = Color.Transparent, Margin = new Padding(0, 2, 0, 6) };
        durationFlow.Controls.Add(new Label { Text = "Max Suspend (s):", AutoSize = true, ForeColor = DarkTheme.TextSecondary, Tag = "secondary", Margin = new Padding(0, 6, 6, 0) });
        _numRescueSeconds = CreateNumeric(15, 5, 30, 0, width: 65);
        _numRescueSeconds.Margin = new Padding(0, 2, 10, 0);
        var btnRefreshHogs = DarkTheme.CreateButton("Refresh Hogs", Color.FromArgb(51, 65, 85), 140, 28);
        btnRefreshHogs.Margin = new Padding(0);
        btnRefreshHogs.Click += (_, _) => PopulateRescueCandidates();
        durationFlow.Controls.AddRange([_numRescueSeconds, btnRefreshHogs]);

        var btnExecuteRescue = DarkTheme.CreateButton("Rescue: Suspend Selected Hogs", DarkTheme.CoralRed, 325, 34, AppGlyph.Bolt);
        btnExecuteRescue.Margin = new Padding(0, 0, 0, 6);
        btnExecuteRescue.Click += (_, _) => ExecuteSelectedRescue();

        var btnResumeRescue = DarkTheme.CreateButton("Resume Suspended Now", DarkTheme.Emerald, 325, 30, AppGlyph.RestoreUndo);
        btnResumeRescue.Click += (_, _) => _host.ResumeRescueNow();

        rescueActionsPanel.Controls.AddRange([lblRescueNote, durationFlow, btnExecuteRescue, btnResumeRescue]);
        rescueSplit.Controls.Add(_chkRescueCandidates, 0, 0);
        rescueSplit.Controls.Add(rescueActionsPanel, 1, 0);
        rescueCard.BodyPanel.Controls.Add(rescueSplit);

        layout.Controls.Add(hangsCard, 0, 0);
        layout.Controls.Add(evCard, 1, 0);
        layout.Controls.Add(rescueCard, 0, 1);

        page.Controls.Add(layout);
        return page;
    }

    private Panel BuildProfilesAndSettingsPage()
    {
        var page = new Panel { BackColor = DarkTheme.BgCanvas };
        DarkTheme.EnableDoubleBuffering(page);
        var split = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 1, BackColor = Color.Transparent };
        split.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 47f));
        split.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 53f));

        // Left: App Profiles
        var profCard = CreateGlassCard("Per-App Profiles", AppGlyph.ShieldCheck, "(Boost / Normal / Restrain / Ignore)", DarkTheme.Indigo);
        var topBar = new FlowLayoutPanel
        {
            Dock = DockStyle.Top,
            Height = 42,
            FlowDirection = FlowDirection.LeftToRight,
            WrapContents = false,
            BackColor = Color.Transparent,
            Padding = new Padding(0, 4, 0, 4)
        };

        _cmbRunningApps = new ComboBox { Width = 185, Margin = new Padding(0, 3, 8, 0) };
        DarkTheme.StyleComboBox(_cmbRunningApps);
        _cmbProfileChoice = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = 105, Margin = new Padding(0, 3, 8, 0) };
        _cmbProfileChoice.Items.AddRange(["Normal", "Boost", "Restrain", "Ignore"]);
        DarkTheme.StyleComboBox(_cmbProfileChoice);
        _cmbProfileChoice.SelectedIndex = 1;

        var btnSaveProfile = DarkTheme.CreateButton("Apply", DarkTheme.Indigo, 84, 30);
        btnSaveProfile.Click += (_, _) =>
        {
            string app = _cmbRunningApps.Text.Trim();
            if (string.IsNullOrWhiteSpace(app) || _cmbProfileChoice.SelectedIndex < 0) return;
            _host.SetAppProfile(app, (AppProfileMode)_cmbProfileChoice.SelectedIndex);
            RefreshProfilesGrid();
        };

        var btnRefreshApps = DarkTheme.CreateButton("↻", Color.FromArgb(51, 65, 85), 36, 30);
        btnRefreshApps.Margin = new Padding(6, 0, 0, 0);
        btnRefreshApps.Click += (_, _) => RefreshRunningAppsDropdown();

        topBar.Controls.AddRange([_cmbRunningApps, _cmbProfileChoice, btnSaveProfile, btnRefreshApps]);

        _gridProfiles = DarkTheme.CreateDarkGrid();
        _gridProfiles.Columns.Add(new DataGridViewTextBoxColumn { Name = "App", HeaderText = "Application (.exe)", FillWeight = 62 });
        _gridProfiles.Columns.Add(new DataGridViewTextBoxColumn { Name = "Mode", HeaderText = "Assigned Profile", FillWeight = 38 });

        var btnRemoveProfile = DarkTheme.CreateButton("Reset Selected to Normal", Color.FromArgb(71, 85, 105), 210, 32);
        btnRemoveProfile.Dock = DockStyle.Bottom;
        btnRemoveProfile.Click += (_, _) =>
        {
            if (_gridProfiles.SelectedRows.Count == 0) return;
            string? app = _gridProfiles.SelectedRows[0].Cells[0].Value?.ToString();
            if (!string.IsNullOrWhiteSpace(app))
            {
                _host.SetAppProfile(app, AppProfileMode.Normal);
                RefreshProfilesGrid();
            }
        };

        profCard.BodyPanel.Controls.Add(_gridProfiles);
        profCard.BodyPanel.Controls.Add(topBar);
        profCard.BodyPanel.Controls.Add(btnRemoveProfile);

        // Right: Thresholds + Availability/Trust Settings
        var rightCol = new TableLayoutPanel { Dock = DockStyle.Fill, RowCount = 2, ColumnCount = 1, BackColor = Color.Transparent };
        rightCol.RowStyles.Add(new RowStyle(SizeType.Percent, 51f));
        rightCol.RowStyles.Add(new RowStyle(SizeType.Percent, 49f));

        var threshCard = CreateGlassCard("Early Warning & Restore Thresholds", AppGlyph.Stopwatch, "(config.json hot-reload)", DarkTheme.SkyCyan);
        var formTable = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 6, Padding = new Padding(4), BackColor = DarkTheme.BgCard, Tag = "card" };
        formTable.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 68f));
        formTable.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 32f));

        _numCpuAlert = CreateNumeric(85, 40, 99, 1);
        _numRamAlert = CreateNumeric(15, 3, 50, 1);
        _numOvershootAlert = CreateNumeric(50, 15, 250, 0);
        _numSustainSec = CreateNumeric(3, 1, 20, 1);
        _numCalmRestoreSec = CreateNumeric(15, 3, 120, 0);
        _numHogCpuPct = CreateNumeric(25, 5, 80, 1);

        AddThresholdRow(formTable, 0, "Total CPU Alert Threshold (%):", _numCpuAlert);
        AddThresholdRow(formTable, 1, "Minimum Available RAM Alert (%):", _numRamAlert);
        AddThresholdRow(formTable, 2, "50ms Probe Max Overshoot (ms):", _numOvershootAlert);
        AddThresholdRow(formTable, 3, "Sustained Breach Duration (s):", _numSustainSec);
        AddThresholdRow(formTable, 4, "Calm Auto-Restore Delay (s):", _numCalmRestoreSec);
        AddThresholdRow(formTable, 5, "Background Hog CPU Target (%):", _numHogCpuPct);

        var btnRow = new FlowLayoutPanel { Dock = DockStyle.Bottom, Height = 38, Padding = new Padding(4, 2, 0, 0), BackColor = Color.Transparent };
        var btnSaveThresh = DarkTheme.CreateButton("Save Thresholds", DarkTheme.Emerald, 148, 32);
        btnSaveThresh.Click += (_, _) =>
        {
            _host.ConfigStore.Update(c =>
            {
                c.Thresholds.CpuAlertPercent = (double)_numCpuAlert.Value;
                c.Thresholds.MinAvailableRamPercent = (double)_numRamAlert.Value;
                c.Thresholds.MaxOvershootMs = (double)_numOvershootAlert.Value;
                c.Thresholds.SustainedAlertSeconds = (double)_numSustainSec.Value;
                c.Thresholds.CalmRestoreSeconds = (double)_numCalmRestoreSec.Value;
                c.Thresholds.BackgroundHogCpuPercent = (double)_numHogCpuPct.Value;
            });
        };
        var btnResetThresh = DarkTheme.CreateButton("Reset Spec Defaults", Color.FromArgb(71, 85, 105), 158, 32);
        btnResetThresh.Margin = new Padding(8, 0, 0, 0);
        btnResetThresh.Click += (_, _) =>
        {
            _host.ConfigStore.Update(c => c.Thresholds = new GuardThresholds());
            SyncControlsFromConfig();
        };
        btnRow.Controls.AddRange([btnSaveThresh, btnResetThresh]);
        threshCard.BodyPanel.Controls.Add(formTable);
        threshCard.BodyPanel.Controls.Add(btnRow);

        var prefsCard = CreateGlassCard("Availability, Trust & Experience", AppGlyph.Gear, null, DarkTheme.Emerald);
        var prefsFlow = new FlowLayoutPanel
        {
            Dock = DockStyle.Fill,
            FlowDirection = FlowDirection.TopDown,
            WrapContents = false,
            AutoScroll = true,
            BackColor = DarkTheme.BgCard
        };

        _chkAutoStart = CreateSettingsCheck("Start with Windows (per-user HKCU Run, minimized to tray)");
        _chkAutoStart.CheckedChanged += (_, _) =>
        {
            if (_suppressControlEvents) return;
            string exe = Environment.ProcessPath ?? string.Empty;
            if (!UserStartupManager.SetEnabled(_chkAutoStart.Checked, exe, out var err, _host.Paths.BaseDirectory))
            {
                MessageBox.Show(this, $"Could not update startup entry:\n{err}", "FreezeGuard Startup", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                SyncControlsFromConfig();
                return;
            }
            _host.ConfigStore.Update(c => c.AutoStartWithWindows = _chkAutoStart.Checked);
        };

        _chkAutoCrashRestart = CreateSettingsCheck("Auto-restart FreezeGuard in Tray if killed or crashed (Watchdog)");
        _chkAutoCrashRestart.CheckedChanged += (_, _) => { if (!_suppressControlEvents) _host.ConfigStore.Update(c => c.AutoRestartAfterCrash = _chkAutoCrashRestart.Checked); };

        _chkAutoContext = CreateSettingsCheck("Auto-yield in Fullscreen Gaming, Presentation & Battery Saver");
        _chkAutoContext.CheckedChanged += (_, _) => { if (!_suppressControlEvents) _host.ConfigStore.Update(c => c.AutoContextModes = _chkAutoContext.Checked); };

        _chkPanicHotkey = CreateSettingsCheck("Enable Global Panic Hotkey (Ctrl + Alt + Shift + F = Restore All + Pause)");
        _chkPanicHotkey.CheckedChanged += (_, _) =>
        {
            if (_suppressControlEvents) return;
            _host.ConfigStore.Update(c => c.PanicHotkeyEnabled = _chkPanicHotkey.Checked);
            UpdatePanicHotkeyRegistration();
        };

        _chkToasts = CreateSettingsCheck("Show actionable floating toasts ([Undo] / [Never Touch App])");
        _chkToasts.CheckedChanged += (_, _) => { if (!_suppressControlEvents) _host.ConfigStore.Update(c => c.ToastsEnabled = _chkToasts.Checked); };

        _chkQuietHours = CreateSettingsCheck("Quiet Hours (silence non-critical toasts 22:00 – 07:00)");
        _chkQuietHours.CheckedChanged += (_, _) => { if (!_suppressControlEvents) _host.ConfigStore.Update(c => c.QuietHoursEnabled = _chkQuietHours.Checked); };

        _chkLearningMode = CreateSettingsCheck("First-Run Learning Mode (48h simulate-only preview before acting)");
        _chkLearningMode.CheckedChanged += (_, _) =>
        {
            if (_suppressControlEvents) return;
            if (_chkLearningMode.Checked) _host.ExtendLearningMode(48);
            else _host.ApplyLearningDecision(enableLiveProtection: true);
        };

        _chkLightTheme = CreateSettingsCheck("Use Light Theme (Fluent Daylight)");
        _chkLightTheme.CheckedChanged += (_, _) =>
        {
            if (_suppressControlEvents) return;
            _host.ConfigStore.Update(c => c.LightTheme = _chkLightTheme.Checked);
            ApplyThemePreference(_chkLightTheme.Checked);
        };

        prefsFlow.Controls.AddRange([_chkAutoStart, _chkAutoCrashRestart, _chkAutoContext, _chkPanicHotkey, _chkToasts, _chkQuietHours, _chkLearningMode, _chkLightTheme]);
        prefsCard.BodyPanel.Controls.Add(prefsFlow);

        rightCol.Controls.Add(threshCard, 0, 0);
        rightCol.Controls.Add(prefsCard, 0, 1);

        split.Controls.Add(profCard, 0, 0);
        split.Controls.Add(rightCol, 1, 0);
        page.Controls.Add(split);
        return page;
    }

    private Panel BuildHistoryPage()
    {
        var page = new Panel { BackColor = DarkTheme.BgCanvas };
        DarkTheme.EnableDoubleBuffering(page);

        var card = CreateGlassCard("Incident Timeline & Audit History", AppGlyph.HistoryClock, "(Rotated history.jsonl)", DarkTheme.Indigo);

        _cmbHistoryFilter = new ComboBox
        {
            DropDownStyle = ComboBoxStyle.DropDownList,
            Width = 175,
            Margin = new Padding(0, 2, 8, 0)
        };
        _cmbHistoryFilter.Items.AddRange(["All Incidents & Actions", "Throttles & Boosts", "Hangs & Rescues", "Restores & Watchdog", "User Undos & Context"]);
        DarkTheme.StyleComboBox(_cmbHistoryFilter);
        _cmbHistoryFilter.SelectedIndex = 0;
        _cmbHistoryFilter.SelectedIndexChanged += (_, _) => RefreshHistoryGrid();

        var btnUndoHistory = DarkTheme.CreateButton("Undo Selected", Color.FromArgb(71, 85, 105), 124, 28);
        btnUndoHistory.Margin = new Padding(0, 0, 8, 0);
        btnUndoHistory.Click += (_, _) =>
        {
            if (_gridHistory.SelectedRows.Count == 0) return;
            if (_gridHistory.SelectedRows[0].Tag is ActionRecord rec && rec.Pid > 0)
            {
                _host.UndoAction(rec);
                RefreshHistoryGrid();
            }
        };

        var btnExportCsv = DarkTheme.CreateButton("Export CSV", DarkTheme.Indigo, 120, 28);
        btnExportCsv.Click += (_, _) => ExportHistoryCsvDialog();

        card.HeaderRightFlow.Controls.AddRange([_cmbHistoryFilter, btnUndoHistory, btnExportCsv]);

        _lblHistoryStats = new Label
        {
            Dock = DockStyle.Top,
            Height = 26,
            Text = "Events: 0",
            ForeColor = DarkTheme.TextSecondary,
            Tag = "secondary",
            Font = DarkTheme.FontBodyBold
        };

        _gridHistory = DarkTheme.CreateDarkGrid();
        _gridHistory.Columns.Add(new DataGridViewTextBoxColumn { Name = "Time", HeaderText = "Local Time", FillWeight = 12 });
        _gridHistory.Columns.Add(new DataGridViewTextBoxColumn { Name = "Kind", HeaderText = "Event Type", FillWeight = 15 });
        _gridHistory.Columns.Add(new DataGridViewTextBoxColumn { Name = "Mode", HeaderText = "Mode", FillWeight = 8 });
        _gridHistory.Columns.Add(new DataGridViewTextBoxColumn { Name = "Proc", HeaderText = "Process (PID)", FillWeight = 17 });
        _gridHistory.Columns.Add(new DataGridViewTextBoxColumn { Name = "Summary", HeaderText = "Action Summary", FillWeight = 24 });
        _gridHistory.Columns.Add(new DataGridViewTextBoxColumn { Name = "Reason", HeaderText = "Trigger / Evidence", FillWeight = 24 });

        card.BodyPanel.Controls.Add(_gridHistory);
        card.BodyPanel.Controls.Add(_lblHistoryStats);
        page.Controls.Add(card);
        return page;
    }

    private Panel BuildTestLabPage()
    {
        var page = new Panel { BackColor = DarkTheme.BgCanvas };
        DarkTheme.EnableDoubleBuffering(page);

        var split = new TableLayoutPanel { Dock = DockStyle.Fill, RowCount = 2, ColumnCount = 1, BackColor = Color.Transparent };
        split.RowStyles.Add(new RowStyle(SizeType.Absolute, 275f));
        split.RowStyles.Add(new RowStyle(SizeType.Percent, 100f));

        var simGrid = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 3, RowCount = 1, BackColor = Color.Transparent };
        simGrid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 33.3f));
        simGrid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 33.3f));
        simGrid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 33.4f));

        var loadCard = CreateGlassCard("Load Generators", AppGlyph.Bolt, "(CpuBomb & MemBomb)", DarkTheme.Amber);
        var loadFlow = new FlowLayoutPanel { Dock = DockStyle.Fill, FlowDirection = FlowDirection.TopDown, WrapContents = false, BackColor = DarkTheme.BgCard };

        var cpuRow = new FlowLayoutPanel { AutoSize = true, BackColor = Color.Transparent };
        cpuRow.Controls.Add(new Label { Text = "Threads:", AutoSize = true, ForeColor = DarkTheme.TextSecondary, Tag = "secondary", Margin = new Padding(0, 6, 4, 0) });
        _numCpuBombThreads = CreateNumeric(Environment.ProcessorCount, 1, 64, 0, width: 56);
        cpuRow.Controls.Add(_numCpuBombThreads);
        cpuRow.Controls.Add(new Label { Text = "Sec:", AutoSize = true, ForeColor = DarkTheme.TextSecondary, Tag = "secondary", Margin = new Padding(6, 6, 4, 0) });
        _numCpuBombSec = CreateNumeric(35, 5, 180, 0, width: 56);
        cpuRow.Controls.Add(_numCpuBombSec);

        var btnCpuBomb = DarkTheme.CreateButton("Launch CpuBomb", DarkTheme.Amber, 250, 34, AppGlyph.Bolt);
        btnCpuBomb.Margin = new Padding(3, 4, 3, 10);
        btnCpuBomb.Click += (_, _) => LaunchChildTool($"--tool cpubomb --threads {(int)_numCpuBombThreads.Value} --seconds {(int)_numCpuBombSec.Value}");

        var memRow = new FlowLayoutPanel { AutoSize = true, BackColor = Color.Transparent };
        memRow.Controls.Add(new Label { Text = "Cap MB:", AutoSize = true, ForeColor = DarkTheme.TextSecondary, Tag = "secondary", Margin = new Padding(0, 6, 4, 0) });
        _numMemBombMb = CreateNumeric(512, 64, 8192, 0, width: 68);
        memRow.Controls.Add(_numMemBombMb);
        memRow.Controls.Add(new Label { Text = "Sec:", AutoSize = true, ForeColor = DarkTheme.TextSecondary, Tag = "secondary", Margin = new Padding(6, 6, 4, 0) });
        _numMemBombSec = CreateNumeric(25, 5, 120, 0, width: 56);
        memRow.Controls.Add(_numMemBombSec);

        var btnMemBomb = DarkTheme.CreateButton("Launch MemBomb (Hard Cap)", DarkTheme.SkyCyan, 250, 34, AppGlyph.RamModule);
        btnMemBomb.SetSolidStyle(Color.FromArgb(14, 116, 144));
        btnMemBomb.Click += (_, _) => LaunchChildTool($"--tool membomb --mb {(int)_numMemBombMb.Value} --seconds {(int)_numMemBombSec.Value}");

        loadFlow.Controls.AddRange([cpuRow, btnCpuBomb, memRow, btnMemBomb]);
        loadCard.BodyPanel.Controls.Add(loadFlow);

        var hangSimCard = CreateGlassCard("Hang Doctor Targets", AppGlyph.HangMedical, "(HangSim & DeadlockSim)", DarkTheme.CoralRed);
        var hangFlow = new FlowLayoutPanel { Dock = DockStyle.Fill, FlowDirection = FlowDirection.TopDown, WrapContents = false, BackColor = DarkTheme.BgCard };

        var btnHangUi = DarkTheme.CreateButton("Open Interactive HangSim", Color.FromArgb(37, 99, 235), 255, 36);
        btnHangUi.Margin = new Padding(3, 6, 3, 10);
        btnHangUi.Click += (_, _) => LaunchChildTool("--tool hangsim --seconds 14");

        var btnDeadlockUi = DarkTheme.CreateButton("Open Win32 Mutex DeadlockSim", DarkTheme.CoralRed, 255, 36);
        btnDeadlockUi.Margin = new Padding(3, 0, 3, 10);
        btnDeadlockUi.Click += (_, _) => LaunchChildTool("--tool deadlocksim --seconds 22");

        var btnStopAll = DarkTheme.CreateButton("Stop All Simulators & Restore", Color.FromArgb(71, 85, 105), 255, 36, AppGlyph.RestoreUndo);
        btnStopAll.Click += (_, _) =>
        {
            StopAllLaunchedSimulators();
            _host.RestoreAllNow("Test Lab Stop All & Restore");
            AppendLabLog("Stopped all active simulator processes and restored all journaled settings.");
        };

        hangFlow.Controls.AddRange([btnHangUi, btnDeadlockUi, btnStopAll]);
        hangSimCard.BodyPanel.Controls.Add(hangFlow);

        var benchCard = CreateGlassCard("Empirical Benchmark", AppGlyph.TestFlask, "(Zero warmup exclusion)", DarkTheme.Emerald);
        var benchFlow = new FlowLayoutPanel { Dock = DockStyle.Fill, FlowDirection = FlowDirection.TopDown, WrapContents = false, BackColor = DarkTheme.BgCard };

        var lblBenchDesc = new Label
        {
            Text = "Runs 5 OFF vs 5 ON runs from t=0s, logging raw CSVs, Time-to-Relief, 60Hz dropped-frame rate, and guardian CPU%/RAM.",
            Size = new Size(275, 62),
            ForeColor = DarkTheme.TextSecondary,
            Tag = "secondary",
            Font = DarkTheme.FontSmall
        };

        var btnQuickProbe = DarkTheme.CreateButton("Run 5s CSV LatencyProbe", Color.FromArgb(51, 65, 85), 255, 34, AppGlyph.Stopwatch);
        btnQuickProbe.Margin = new Padding(3, 6, 3, 10);
        btnQuickProbe.Click += async (_, _) =>
        {
            string csv = Path.Combine(_host.Paths.BenchmarksDirectory, $"probe_{DateTime.Now:HHmmss}.csv");
            AppendLabLog($"Running 5s LatencyProbe -> {csv} ...");
            var res = await Task.Run(() => LatencyProbeTool.RunAndLogToCsv(csv, durationSeconds: 5, targetSleepMs: 15));
            AppendLabLog($"LatencyProbe complete ({res.SampleCount} samples): Median={res.MedianOvershootMs:F3} ms | p95={res.P95OvershootMs:F3} ms | p99={res.P99OvershootMs:F3} ms | Max={res.MaxOvershootMs:F3} ms");
        };

        _btnRunBenchmark = DarkTheme.CreateButton("Run Full 5x5 Benchmark Suite", DarkTheme.Emerald, 255, 38, AppGlyph.BarChart);
        _btnRunBenchmark.Click += async (_, _) => await RunInteractiveBenchmarkAsync(runsPerMode: 5, durSec: 12);

        benchFlow.Controls.AddRange([lblBenchDesc, btnQuickProbe, _btnRunBenchmark]);
        benchCard.BodyPanel.Controls.Add(benchFlow);

        simGrid.Controls.Add(loadCard, 0, 0);
        simGrid.Controls.Add(hangSimCard, 1, 0);
        simGrid.Controls.Add(benchCard, 2, 0);

        var outCard = CreateGlassCard("Test Lab & Benchmark Output", AppGlyph.Info, null, DarkTheme.SkyCyan);
        _txtLabConsole = new TextBox
        {
            Dock = DockStyle.Fill,
            Multiline = true,
            ReadOnly = true,
            ScrollBars = ScrollBars.Vertical,
            BackColor = DarkTheme.BgInput,
            ForeColor = DarkTheme.TextPrimary,
            BorderStyle = BorderStyle.FixedSingle,
            Font = DarkTheme.FontMono,
            Text = "FreezeGuard Test Lab Ready.\r\nUse the controls above to launch bounded simulators or execute the empirical 5-OFF / 5-ON responsiveness benchmark.\r\n"
        };
        outCard.BodyPanel.Controls.Add(_txtLabConsole);

        split.Controls.Add(simGrid, 0, 0);
        split.Controls.Add(outCard, 0, 1);
        page.Controls.Add(split);
        return page;
    }

    public void SelectPage(int index)
    {
        if (index < 0 || index >= _pages.Length) return;
        _activePageIndex = index;
        for (int i = 0; i < _pages.Length; i++)
        {
            _pages[i].Visible = i == index;
            var nav = _navButtons[i];
            nav.IsActiveNav = i == index;
            if (i == index)
            {
                nav.SetGradientStyle(
                    Color.FromArgb(37, 99, 235),
                    Color.FromArgb(59, 130, 246),
                    Color.FromArgb(120, 180, 255),
                    Color.White);
            }
            else
            {
                nav.SetGradientStyle(
                    DarkTheme.BgSidebar,
                    DarkTheme.BgSidebar,
                    DarkTheme.BgSidebar,
                    DarkTheme.TextSecondary);
            }
        }

        if (index == 1) RefreshImpactAndSafetyView();
        if (index == 2) PopulateRescueCandidates();
        if (index == 3) { RefreshRunningAppsDropdown(); RefreshProfilesGrid(); SyncControlsFromConfig(); }
        if (index == 4) RefreshHistoryGrid();
    }

    public void RenderTickState(EngineTickState state)
    {
        _latestRenderedState = state;
        var snap = state.Snapshot;
        var cfg = state.Config;
        var thresholds = cfg.GetEffectiveThresholds();
        bool hasActiveRescueOrAlertHang = state.SuspendedCount > 0 || (state.ActiveHangs.Count > 0 && snap.EngineState == GuardEngineState.Alerted);
        bool isLearning = state.Learning.State != LearningState.Off;
        var accent = DarkTheme.GetStateAccent(snap.EngineState, cfg.DryRun, hasActiveRescueOrAlertHang, isLearning);

        string stateLabel = snap.EngineState switch
        {
            GuardEngineState.Paused => state.PausedUntilUtc.HasValue
                ? $"PAUSED ({state.PausedUntilUtc.Value.ToLocalTime():HH:mm})"
                : "PAUSED",
            _ when isLearning => $"LEARNING • {snap.CurrentPollIntervalMs}ms",
            GuardEngineState.Alerted => cfg.DryRun
                ? $"DRY-RUN ALERT • {snap.CurrentPollIntervalMs}ms"
                : $"ALERTED • {snap.CurrentPollIntervalMs}ms",
            _ => cfg.DryRun
                ? $"DRY-RUN CALM • {snap.CurrentPollIntervalMs}ms"
                : $"CALM • {snap.CurrentPollIntervalMs}ms"
        };

        _pillState.UpdateBadge(stateLabel, accent, showDot: true);
        _pillContext.UpdateBadge($"Context: {state.Context.Label}",
            state.Context.Mode == ContextMode.Work ? DarkTheme.SkyCyan : DarkTheme.Amber,
            showDot: false,
            customFill: DarkTheme.BgCardElevated);

        int activeCount = state.ActiveJournalEntries.Count;
        _btnRestoreAll.Text = $"Restore All ({activeCount})";
        if (activeCount > 0)
            _btnRestoreAll.SetGradientStyle(DarkTheme.Indigo, Color.FromArgb(67, 56, 202), Color.FromArgb(129, 140, 248));
        else
            _btnRestoreAll.SetGradientStyle(DarkTheme.BgCardElevated, DarkTheme.BgCard, DarkTheme.BorderSubtle, DarkTheme.TextPrimary);

        if (state.Learning.State == LearningState.Learning || state.Learning.State == LearningState.ReadyForDecision)
        {
            _lblLearningText.Text = LearningModeEvaluator.FormatStatusText(state.Learning);
            _btnLearningEnable.Text = state.Learning.State == LearningState.ReadyForDecision
                ? "Enable Live Protection"
                : "Switch to Live Now";
            _bannerLearning.Visible = true;
        }
        else
        {
            _bannerLearning.Visible = false;
        }

        if (state.Alert.HeadroomPromptEligible && state.Alert.ForegroundSaturator is { } fgSat)
        {
            _lblHeadroomText.Text =
                $"Foreground app '{fgSat.DisplayName}' (PID {fgSat.Identity.Pid}) is using {fgSat.CpuPercent:F1}% CPU. Reserve 1 logical core for Windows responsiveness?";
            _bannerHeadroom.Visible = true;
        }
        else
        {
            _bannerHeadroom.Visible = false;
        }

        if (state.SuspendedCount > 0)
        {
            _lblRescueText.Text =
                $"RESCUE ACTIVE: {state.SuspendedCount} background hog(s) suspended — Auto-resuming in {state.RescueRemainingSeconds:F1} s";
            _bannerRescue.Visible = true;
        }
        else
        {
            _bannerRescue.Visible = false;
        }

        if (_activePageIndex == 0)
        {
            _cardCpu.ThresholdLineValue = thresholds.CpuAlertPercent;
            _cardCpu.PushSample(
                snap.TotalCpuPercent,
                $"{snap.TotalCpuPercent:F1}%",
                $"Alert > {thresholds.CpuAlertPercent:F0}% (for {thresholds.SustainedAlertSeconds:F1}s)",
                snap.TotalCpuPercent > thresholds.CpuAlertPercent ? DarkTheme.Amber : DarkTheme.BlueGlow);

            _cardRam.ThresholdLineValue = thresholds.MinAvailableRamPercent;
            _cardRam.PushSample(
                snap.AvailableRamPercent,
                $"{snap.AvailableRamPercent:F1}% ({snap.AvailableRamGb:F1} GB)",
                $"Alert < {thresholds.MinAvailableRamPercent:F0}% (of {snap.TotalRamGb:F1} GB)",
                snap.AvailableRamPercent < thresholds.MinAvailableRamPercent ? DarkTheme.CoralRed : DarkTheme.Emerald);

            _cardOvershoot.ThresholdLineValue = thresholds.MaxOvershootMs;
            _cardOvershoot.PushSample(
                snap.SchedulerOvershootMs,
                $"{snap.SchedulerOvershootMs:F1} ms",
                $"50ms probe alert > {thresholds.MaxOvershootMs:F0} ms",
                snap.SchedulerOvershootMs > thresholds.MaxOvershootMs ? DarkTheme.CoralRed : DarkTheme.Indigo);

            _cardMitigations.PushSample(
                activeCount,
                $"{activeCount} active",
                $"Foreground: {Truncate(snap.ForegroundAppName, 22)} ({snap.ForegroundCpuPercent:F1}%)",
                activeCount > 0 ? DarkTheme.Amber : DarkTheme.Emerald);

            _latestProcesses = snap.Processes;
            UpdateProcessesGrid(snap.Processes);
        }

        if (_activePageIndex == 1)
            RefreshImpactAndSafetyView(state);

        if (_activePageIndex == 2 || state.ActiveHangs.Count != _latestHangs.Count)
        {
            _latestHangs = state.ActiveHangs;
            if (_activePageIndex == 2)
                UpdateHangDoctorView();
        }
    }

    private void OnHostStateUpdated(EngineTickState state)
    {
        if (!Visible || WindowState == FormWindowState.Minimized || !IsHandleCreated)
            return;

        BeginInvokeSafe(() => RenderTickState(state));
    }

    private void OnHostActionLogged(ActionRecord record)
    {
        if (!IsHandleCreated) return;
        BeginInvokeSafe(() =>
        {
            PrependLiveActionRow(record);
            if (_activePageIndex == 4 && Visible)
                RefreshHistoryGrid();
        });
    }

    private void UpdateProcessesGrid(IReadOnlyList<ProcessSample> processes)
    {
        int selectedPid = _gridProcesses.SelectedRows.Count > 0 &&
                          _gridProcesses.SelectedRows[0].Tag is ProcessSample selPs
            ? selPs.Identity.Pid
            : -1;

        string filter = _searchProcesses.InnerBox.Text.Trim();
        IEnumerable<ProcessSample> query = processes;
        if (!string.IsNullOrEmpty(filter))
        {
            query = processes.Where(p =>
                p.DisplayName.Contains(filter, StringComparison.OrdinalIgnoreCase) ||
                p.Identity.Pid.ToString().Contains(filter, StringComparison.Ordinal));
        }

        var top = query.Take(35).ToList();
        _gridProcesses.SuspendLayout();
        try
        {
            while (_gridProcesses.Rows.Count > top.Count)
                _gridProcesses.Rows.RemoveAt(_gridProcesses.Rows.Count - 1);
            while (_gridProcesses.Rows.Count < top.Count)
                _gridProcesses.Rows.Add();

            for (int i = 0; i < top.Count; i++)
            {
                var p = top[i];
                var row = _gridProcesses.Rows[i];
                row.Tag = p;
                row.Cells[0].Value = p.Identity.Pid;
                row.Cells[1].Value = p.DisplayName;
                row.Cells[2].Value = FormatRoleBadge(p);
                row.Cells[3].Value = $"{p.CpuPercent:F1}%";
                row.Cells[4].Value = $"{p.WorkingSetMb:F1}";

                if (p.Identity.Pid == selectedPid)
                    row.Selected = true;
            }
        }
        finally
        {
            _gridProcesses.ResumeLayout();
        }
    }

    private void OnProcessesGridCellPainting(object? sender, DataGridViewCellPaintingEventArgs e)
    {
        if (e.RowIndex < 0 || e.RowIndex >= _gridProcesses.Rows.Count || e.Graphics is null)
            return;

        var row = _gridProcesses.Rows[e.RowIndex];
        if (row.Tag is not ProcessSample p)
            return;

        // Custom Process column: Windows executable icon + process name
        if (e.ColumnIndex == 1)
        {
            e.PaintBackground(e.ClipBounds, true);
            var g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;

            var iconBmp = ProcessIconCache.GetIconBitmap(p.Identity.ExecutablePath);
            int iconY = e.CellBounds.Y + (e.CellBounds.Height - 16) / 2;
            int iconX = e.CellBounds.X + 8;

            if (iconBmp is not null)
            {
                g.DrawImage(iconBmp, iconX, iconY, 16, 16);
            }
            else if (p.Identity.Name.StartsWith("FreezeGuard", StringComparison.OrdinalIgnoreCase))
            {
                VectorIcons.DrawBrandLogo(g, new Rectangle(iconX, iconY, 16, 16));
            }
            else
            {
                Color dotCol = p.IsProtected ? DarkTheme.Emerald : p.IsForeground ? DarkTheme.BlueGlow : DarkTheme.TextMuted;
                VectorIcons.DrawGlyph(g, p.IsProtected ? AppGlyph.ShieldSolid : AppGlyph.CpuChip, new RectangleF(iconX + 1, iconY + 1, 14, 14), dotCol, 1.4f);
            }

            var textRect = new Rectangle(iconX + 22, e.CellBounds.Y, e.CellBounds.Width - 32, e.CellBounds.Height);
            TextRenderer.DrawText(
                g,
                p.DisplayName,
                DarkTheme.FontBody,
                textRect,
                DarkTheme.TextPrimary,
                TextFormatFlags.VerticalCenter | TextFormatFlags.Left | TextFormatFlags.NoPrefix | TextFormatFlags.EndEllipsis);

            e.Handled = true;
        }
        // Custom Guard Status column: Colored Rounded Status Pill Badge
        else if (e.ColumnIndex == 2)
        {
            e.PaintBackground(e.ClipBounds, true);
            var g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;

            var (label, pillColor, glyph) = p.RoleState switch
            {
                ProcessRoleState.SuspendedRescue => ("Suspended", DarkTheme.CoralRed, (AppGlyph?)AppGlyph.Bolt),
                ProcessRoleState.ThrottledStage3 => ("Stage 3 (1 Core)", DarkTheme.Amber, AppGlyph.Bolt),
                ProcessRoleState.ThrottledStage2 => ("Stage 2 (Mem)", DarkTheme.Amber, AppGlyph.Bolt),
                ProcessRoleState.ThrottledStage1 => ("Stage 1 (EcoQoS)", DarkTheme.Amber, AppGlyph.Bolt),
                ProcessRoleState.HeadroomLimited => ("Headroom", DarkTheme.Amber, AppGlyph.Bolt),
                ProcessRoleState.ForegroundBoosted => ("FG Boosted", DarkTheme.BlueGlow, AppGlyph.Star),
                ProcessRoleState.Foreground => ("Foreground", DarkTheme.BlueGlow, AppGlyph.Star),
                ProcessRoleState.Protected => ("Protected", DarkTheme.Emerald, AppGlyph.ShieldSolid),
                ProcessRoleState.Ignored => ("Ignored", DarkTheme.SlateGray, AppGlyph.ShieldSolid),
                _ => ("Normal", DarkTheme.SlateGray, null)
            };

            bool isNeutral = p.RoleState == ProcessRoleState.Normal;
            Color bg = isNeutral
                ? DarkTheme.BlendColor(DarkTheme.BgCard, DarkTheme.TextMuted, DarkTheme.IsLight ? 0.10 : 0.14)
                : DarkTheme.BlendColor(DarkTheme.BgCard, pillColor, DarkTheme.IsLight ? 0.15 : 0.22);
            Color rim = isNeutral
                ? DarkTheme.BorderSubtle
                : DarkTheme.BlendColor(DarkTheme.BorderSubtle, pillColor, 0.55);
            Color fg = isNeutral ? DarkTheme.TextSecondary : pillColor;

            int pillW = Math.Min(e.CellBounds.Width - 8, 134);
            var pillRect = new Rectangle(e.CellBounds.X + 4, e.CellBounds.Y + 4, pillW, e.CellBounds.Height - 9);
            using var path = DarkTheme.CreateRoundedRect(pillRect, pillRect.Height / 2);
            using var fillBrush = new SolidBrush(bg);
            using var rimPen = new Pen(rim, 1f);
            g.FillPath(fillBrush, path);
            g.DrawPath(rimPen, path);

            int tx = pillRect.X + 8;
            if (glyph.HasValue)
            {
                VectorIcons.DrawGlyph(g, glyph.Value, new RectangleF(tx, pillRect.Y + (pillRect.Height - 11) / 2f, 11, 11), fg, 1.4f);
                tx += 14;
            }
            TextRenderer.DrawText(
                g,
                label,
                DarkTheme.FontSmall,
                new Rectangle(tx, pillRect.Y, pillRect.Right - tx - 6, pillRect.Height),
                fg,
                (glyph.HasValue ? TextFormatFlags.Left : TextFormatFlags.HorizontalCenter) | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix | TextFormatFlags.EndEllipsis);

            e.Handled = true;
        }
    }

    private void OnActionsGridCellPainting(object? sender, DataGridViewCellPaintingEventArgs e)
    {
        if (e.RowIndex < 0 || e.RowIndex >= _gridLiveActions.Rows.Count || e.Graphics is null)
            return;
        if (e.ColumnIndex != 0)
            return;

        var row = _gridLiveActions.Rows[e.RowIndex];
        if (row.Tag is not ActionRecord rec)
            return;

        e.PaintBackground(e.ClipBounds, true);
        var g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;

        Color dotColor = GetActionColor(rec);
        float cy = e.CellBounds.Y + e.CellBounds.Height / 2f;
        using var glow = new SolidBrush(Color.FromArgb(75, dotColor));
        using var dot = new SolidBrush(dotColor);
        g.FillEllipse(glow, e.CellBounds.X + 7, cy - 5, 10, 10);
        g.FillEllipse(dot, e.CellBounds.X + 9, cy - 3, 6, 6);

        var txtRect = new Rectangle(e.CellBounds.X + 22, e.CellBounds.Y, e.CellBounds.Width - 24, e.CellBounds.Height);
        TextRenderer.DrawText(
            g,
            rec.TimestampUtc.ToLocalTime().ToString("HH:mm:ss"),
            DarkTheme.FontBody,
            txtRect,
            DarkTheme.TextSecondary,
            TextFormatFlags.VerticalCenter | TextFormatFlags.Left | TextFormatFlags.NoPrefix);

        e.Handled = true;
    }

    private void RefreshImpactAndSafetyView(EngineTickState? state = null)
    {
        state ??= _latestRenderedState ?? _host.LatestState;
        var hist = _host.History.GetAll();
        var imp = state?.Impact ?? _host.ImpactTracker.Summarize(hist, TimeSpan.FromDays(7));
        var suggs = state?.Suggestions ?? ProfileSuggestionEngine.Analyze(hist, _host.ConfigStore.Current);
        var active = state?.ActiveJournalEntries ?? _host.Journal.GetEntries();

        _lblImpactHeadline.Text = imp.Headline;
        _lblImpactHeadline.ForeColor = imp.LiveIncidents > 0 ? DarkTheme.Emerald : DarkTheme.SkyCyan;

        string ttrStr = imp.MedianTimeToReliefSeconds.HasValue ? $"{imp.MedianTimeToReliefSeconds.Value:F2} s" : "—";
        string ovStr = imp.AvgPeakOvershootMs.HasValue && imp.AvgPostReliefOvershootMs.HasValue
            ? $"{imp.AvgPeakOvershootMs.Value:F1} ms -> {imp.AvgPostReliefOvershootMs.Value:F1} ms"
            : "—";

        _lblImpactGridStats.Text =
            $"7-Day Episodes:      {imp.Incidents} ({imp.LiveIncidents} live, {imp.SimulatedIncidents} simulated)\r\n" +
            $"Mitigations:         {imp.MitigationsApplied} live / {imp.MitigationsSimulated} previewed\r\n" +
            $"Median Relief Time:  {ttrStr}\r\n" +
            $"Scheduler Overshoot: {ovStr}\r\n" +
            $"Hangs Diagnosed:     {imp.HangsDiagnosed}   |   Rescues: {imp.Rescues}\r\n" +
            $"Watchdog Recoveries: {imp.WatchdogRecoveries}   |   User Undos: {imp.UserUndos}";

        _gridSuggestions.SuspendLayout();
        try
        {
            _gridSuggestions.Rows.Clear();
            if (suggs.Count == 0)
                _gridSuggestions.Rows.Add("None yet", "—", "FreezeGuard will suggest Restrain or Ignore profiles automatically from repeated history.");
            else
            {
                foreach (var s in suggs)
                {
                    int rowIdx = _gridSuggestions.Rows.Add(s.AppName, s.Suggested.ToString(), s.Reason);
                    _gridSuggestions.Rows[rowIdx].Tag = s;
                }
            }
        }
        finally
        {
            _gridSuggestions.ResumeLayout();
        }

        _lblSafetyBadge.Text = active.Count == 0
            ? "● USER-MODE ONLY • 100% REVERSIBLE • JOURNAL CLEAN (0 ACTIVE)"
            : $"▲ USER-MODE ONLY • {active.Count} REVERSIBLE MODIFICATION(S) TRACKED";
        _lblSafetyBadge.ForeColor = active.Count == 0 ? DarkTheme.Emerald : DarkTheme.Amber;

        _gridActiveMods.Rows.Clear();
        foreach (var e in active)
        {
            string baseStr = $"Prio={Win32ProcessMutator.FormatPriority(e.Baseline.OriginalPriorityClass)}, Mem={e.Baseline.OriginalMemoryPriority}";
            var curParts = new List<string>();
            if (e.IsSuspended) curParts.Add("Suspended (Rescue)");
            if (e.CurrentThrottleStage == MitigationStage.Stage1_BelowNormalAndEcoQoS) curParts.Add("Stage 1: EcoQoS");
            else if (e.CurrentThrottleStage == MitigationStage.Stage2_LowMemoryPriority) curParts.Add("Stage 2: Low Mem");
            else if (e.CurrentThrottleStage == MitigationStage.Stage3_LeaveOneCoreFree) curParts.Add("Stage 3: 1 Core Free");
            if (e.IsForegroundBoosted) curParts.Add("FG Boost");
            if (e.IsHeadroomLimited) curParts.Add("Headroom");
            string curStr = curParts.Count > 0 ? string.Join(" + ", curParts) : "Baseline";

            int rIdx = _gridActiveMods.Rows.Add(e.Pid, e.ProcessName, baseStr, curStr);
            _gridActiveMods.Rows[rIdx].Tag = e;
        }
    }

    private void RefreshProtectedCatalog()
    {
        string filter = _searchProtected.InnerBox.Text.Trim();
        _listProtectedCatalog.BeginUpdate();
        try
        {
            _listProtectedCatalog.Items.Clear();
            _listProtectedCatalog.Items.Add("★ Dynamic Rule: Active Foreground App (Auto-Restored on Focus)");
            _listProtectedCatalog.Items.Add("★ Dynamic Rule: Session 0 Services & C:\\Windows\\* OS Binaries");
            _listProtectedCatalog.Items.Add("★ Dynamic Rule: Any App with User Profile = Ignore");
            foreach (var name in ProcessSafetyPolicy.GetCriticalProcessCatalog())
            {
                if (string.IsNullOrEmpty(filter) || name.Contains(filter, StringComparison.OrdinalIgnoreCase))
                    _listProtectedCatalog.Items.Add($"  • {name}");
            }
        }
        finally
        {
            _listProtectedCatalog.EndUpdate();
        }
    }

    private void UpdateHangDoctorView()
    {
        _gridHangs.Rows.Clear();
        foreach (var h in _latestHangs)
        {
            int idx = _gridHangs.Rows.Add(h.Pid, h.WindowTitle, h.CategoryLabel);
            _gridHangs.Rows[idx].Tag = h;
            _gridHangs.Rows[idx].Cells[2].Style.ForeColor = h.Category == HangCategory.PossibleDeadlock
                ? DarkTheme.CoralRed
                : DarkTheme.Amber;
        }

        if (_latestHangs.Count == 0)
        {
            _lblHangBadge.Text = "No hung windows currently detected — Desktop message pumps healthy";
            _lblHangBadge.ForeColor = DarkTheme.Emerald;
            _lblHangAdviceHeadline.Text = "Everything is responsive.";
            _lblHangAdviceDetail.Text = "Tip: Open 'Test Lab & Benchmark' to launch HangSim or DeadlockSim and inspect a real Win32 hang & WCT cycle.";
        }
        else
        {
            _gridHangs.Rows[0].Selected = true;
            RenderSelectedHangEvidence();
        }
    }

    private void RenderSelectedHangEvidence()
    {
        if (_gridHangs.SelectedRows.Count == 0 || _gridHangs.SelectedRows[0].Tag is not HangDiagnosis diag)
            return;

        string pidPart = diag.WindowTitle.Contains($"PID {diag.Pid}", StringComparison.OrdinalIgnoreCase)
            ? $"UI TID {diag.UiThreadId}"
            : $"PID {diag.Pid}, UI TID {diag.UiThreadId}";
        _lblHangBadge.Text = $"[{diag.CategoryLabel.ToUpperInvariant()}]  {diag.WindowTitle} ({pidPart})";
        _lblHangBadge.ForeColor = diag.Category == HangCategory.PossibleDeadlock ? DarkTheme.CoralRed : DarkTheme.Amber;

        var advice = HangAdvisor.Explain(diag);
        _lblHangAdviceHeadline.Text = advice.Headline;
        _lblHangAdviceDetail.Text = advice.Detail;
        _txtHangEvidence.Text = HangAdvisor.BuildDiagnosticReportText(diag);
    }

    private void CopySelectedHangReport()
    {
        if (_gridHangs.SelectedRows.Count > 0 && _gridHangs.SelectedRows[0].Tag is HangDiagnosis diag)
        {
            Clipboard.SetText(HangAdvisor.BuildDiagnosticReportText(diag));
            MessageBox.Show(this, "Hang Doctor diagnostic report copied to clipboard.", "FreezeGuard", MessageBoxButtons.OK, MessageBoxIcon.Information);
        }
        else if (!string.IsNullOrWhiteSpace(_txtHangEvidence.Text))
        {
            Clipboard.SetText(_txtHangEvidence.Text);
        }
    }

    private void PopulateRescueCandidates()
    {
        _chkRescueCandidates.Items.Clear();
        _rescueCandidateBacking.Clear();

        var snap = (_latestRenderedState ?? _host.LatestState)?.Snapshot;
        if (snap is null) return;

        var candidates = snap.Processes
            .Where(p => _host.SafetyPolicy.CanThrottle(p) && (p.CpuPercent >= 1.0 || p.WorkingSetMb >= 50.0))
            .OrderByDescending(p => p.CpuPercent)
            .ThenByDescending(p => p.WorkingSetBytes)
            .Take(12)
            .ToList();

        foreach (var c in candidates)
        {
            _rescueCandidateBacking.Add(c);
            bool precheck = c.CpuPercent >= 20.0 || !string.IsNullOrEmpty(c.ToolTag);
            _chkRescueCandidates.Items.Add(
                $"{c.DisplayName,-28} | PID {c.Identity.Pid,-6} | CPU {c.CpuPercent,5:F1}% | RAM {c.WorkingSetMb,6:F0} MB",
                precheck);
        }
    }

    private void ExecuteSelectedRescue()
    {
        var selected = new List<ProcessSample>();
        foreach (int idx in _chkRescueCandidates.CheckedIndices)
        {
            if (idx >= 0 && idx < _rescueCandidateBacking.Count)
                selected.Add(_rescueCandidateBacking[idx]);
        }

        if (selected.Count == 0)
        {
            MessageBox.Show(this, "Select at least one background hog to suspend (up to 30 s).", "FreezeGuard Rescue", MessageBoxButtons.OK, MessageBoxIcon.Information);
            return;
        }

        string hangCtx = _latestHangs.Count > 0
            ? $"Rescuing hung app '{_latestHangs[0].WindowTitle}' ({_latestHangs[0].CategoryLabel})"
            : "Manual user-approved Rescue temporary hog suspension";

        int secs = (int)_numRescueSeconds.Value;
        var confirm = MessageBox.Show(
            this,
            $"Temporarily suspend {selected.Count} selected background process(es) for {secs} seconds?\n\n" +
            "• Protected processes and the foreground app are excluded.\n" +
            "• Changes are written to journal.json first and guaranteed to auto-resume after the timer expires (or if FreezeGuard exits).",
            "Confirm FreezeGuard Rescue",
            MessageBoxButtons.YesNo,
            MessageBoxIcon.Warning);

        if (confirm == DialogResult.Yes)
        {
            _host.ExecuteUserRescue(selected, hangCtx, secs);
            PopulateRescueCandidates();
        }
    }

    private void UndoSelectedLiveAction()
    {
        if (_gridLiveActions.SelectedRows.Count == 0) return;
        if (_gridLiveActions.SelectedRows[0].Tag is ActionRecord rec)
            _host.UndoAction(rec);
    }

    private void NeverTouchSelectedLiveAction()
    {
        if (_gridLiveActions.SelectedRows.Count == 0) return;
        if (_gridLiveActions.SelectedRows[0].Tag is ActionRecord rec && rec.Pid > 0)
        {
            _host.NeverTouchApp(rec.ProcessName);
            _host.UndoAction(rec);
        }
    }

    private void RefreshRunningAppsDropdown()
    {
        var snap = (_latestRenderedState ?? _host.LatestState)?.Snapshot;
        if (snap is null) return;

        var names = snap.Processes
            .Where(p => !p.IsProtected)
            .Select(p => string.IsNullOrEmpty(p.ToolTag) ? p.Identity.Name : p.ToolTag!)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .OrderBy(n => n)
            .ToArray();

        string prev = _cmbRunningApps.Text;
        _cmbRunningApps.Items.Clear();
        _cmbRunningApps.Items.AddRange(names);
        if (!string.IsNullOrWhiteSpace(prev))
            _cmbRunningApps.Text = prev;
        else if (names.Length > 0)
            _cmbRunningApps.SelectedIndex = 0;
    }

    private void RefreshProfilesGrid()
    {
        _gridProfiles.Rows.Clear();
        foreach (var kv in _host.ConfigStore.Current.AppProfiles.OrderBy(k => k.Key))
            _gridProfiles.Rows.Add(kv.Key, kv.Value.ToString());
    }

    private void RefreshHistoryGrid()
    {
        var all = _host.History.GetAll();
        int filter = _cmbHistoryFilter.SelectedIndex;

        IEnumerable<ActionRecord> query = all;
        if (filter == 1)
            query = all.Where(r => r.Kind is ActionKind.ThrottleStage1 or ActionKind.ThrottleStage2 or ActionKind.ThrottleStage3 or ActionKind.ForegroundBoost or ActionKind.HeadroomLimit);
        else if (filter == 2)
            query = all.Where(r => r.Kind is ActionKind.HangDetected or ActionKind.RescueSuspend or ActionKind.RescueResume);
        else if (filter == 3)
            query = all.Where(r => r.Kind is ActionKind.RestoreProcess or ActionKind.RestoreAll or ActionKind.WatchdogRecovery or ActionKind.ForegroundRestore);
        else if (filter == 4)
            query = all.Where(r => r.Kind is ActionKind.UserUndo or ActionKind.ContextChanged);

        var filtered = query.TakeLast(250).Reverse().ToList();

        int throttles = all.Count(r => r.Kind is ActionKind.ThrottleStage1 or ActionKind.ThrottleStage2 or ActionKind.ThrottleStage3);
        int hangs = all.Count(r => r.Kind == ActionKind.HangDetected);
        int rescues = all.Count(r => r.Kind == ActionKind.RescueSuspend);
        int undos = all.Count(r => r.Kind == ActionKind.UserUndo);
        _lblHistoryStats.Text = $"Events: {all.Count}  |  Throttles: {throttles}  |  Hangs: {hangs}  |  Rescues: {rescues}  |  Undos: {undos}";

        _gridHistory.SuspendLayout();
        try
        {
            _gridHistory.Rows.Clear();
            foreach (var r in filtered)
            {
                int rowIdx = _gridHistory.Rows.Add(
                    r.TimestampUtc.ToLocalTime().ToString("HH:mm:ss"),
                    r.Kind.ToString(),
                    r.IsDryRun ? "Dry-Run" : "Live",
                    r.Pid > 0 ? $"{r.ProcessName} ({r.Pid})" : r.ProcessName,
                    r.Summary,
                    r.Reason);
                _gridHistory.Rows[rowIdx].Tag = r;
            }
        }
        finally
        {
            _gridHistory.ResumeLayout();
        }
    }

    private void ExportHistoryCsvDialog()
    {
        using var sfd = new SaveFileDialog
        {
            Title = "Export FreezeGuard Incident History to CSV",
            Filter = "CSV Files (*.csv)|*.csv",
            FileName = $"FreezeGuard_History_{DateTime.Now:yyyyMMdd_HHmmss}.csv"
        };
        if (sfd.ShowDialog(this) == DialogResult.OK)
        {
            _host.History.ExportToCsv(sfd.FileName);
            MessageBox.Show(this, $"Exported incident timeline to:\n{sfd.FileName}", "CSV Export Complete", MessageBoxButtons.OK, MessageBoxIcon.Information);
        }
    }

    private void LaunchChildTool(string args)
    {
        string exe = Environment.ProcessPath ?? string.Empty;
        if (string.IsNullOrWhiteSpace(exe) || !File.Exists(exe))
        {
            AppendLabLog("Cannot locate current FreezeGuard executable path.");
            return;
        }

        var proc = Process.Start(new ProcessStartInfo
        {
            FileName = exe,
            Arguments = $"{args} --dir \"{_host.Paths.BaseDirectory.TrimEnd('\\')}\"",
            UseShellExecute = false,
            WorkingDirectory = _host.Paths.BaseDirectory
        });

        if (proc is not null)
        {
            _launchedTools.Add(proc);
            AppendLabLog($"Launched simulator PID {proc.Id}: FreezeGuard {args}");
        }
    }

    private void StopAllLaunchedSimulators()
    {
        foreach (var p in _launchedTools)
        {
            try { if (!p.HasExited) p.Kill(); } catch { }
            p.Dispose();
        }
        _launchedTools.Clear();
    }

    private async Task RunQuickSelfVerifyAsync()
    {
        SelectPage(5);
        await RunInteractiveBenchmarkAsync(runsPerMode: 2, durSec: 9);
    }

    private async Task RunInteractiveBenchmarkAsync(int runsPerMode, int durSec)
    {
        string exe = Environment.ProcessPath ?? string.Empty;
        if (!File.Exists(exe)) return;

        _btnRunBenchmark.Enabled = false;
        _btnProvePc.Enabled = false;
        bool wasPaused = _host.IsPaused;
        _host.SetPaused(true);
        _host.RestoreAllNow("Preparing clean baseline for Benchmark");

        try
        {
            AppendLabLog("================================================================");
            var report = await Task.Run(() => BenchmarkRunner.ExecuteSuite(
                exe,
                _host.Paths,
                runsPerMode: runsPerMode,
                runDurationSeconds: durSec,
                msg => BeginInvokeSafe(() => AppendLabLog(msg))));

            AppendLabLog("----------------------------------------------------------------");
            AppendLabLog($"OFF ({runsPerMode} runs): Full p50={report.OffMedianOfMediansMs:F3} ms | Full p99={report.OffMedianP99Ms:F3} ms | Dropped >16.6ms={report.OffMissedFramePercent:F1}%");
            AppendLabLog($"ON  ({runsPerMode} runs): Full p50={report.OnMedianOfMediansMs:F3} ms | Full p99={report.OnMedianP99Ms:F3} ms | Dropped >16.6ms={report.OnMissedFramePercent:F1}%");
            AppendLabLog($"Post-Relief: p50={report.PostReliefMedianMs:F3} ms | p99={report.PostReliefP99Ms:F3} ms | Median Time-to-Relief={report.MedianTimeToReliefSec?.ToString("F2") ?? "N/A"} s");
            AppendLabLog($"Guardian Overhead: CPU={report.AvgGuardianCpuPercent:F2}% | RAM={report.AvgGuardianRamMb:F1} MB");
            AppendLabLog($"Conclusion: {report.HonestConclusion}");
            AppendLabLog($"Full Report: {report.MarkdownReportPath}");
        }
        finally
        {
            _host.SetPaused(wasPaused);
            _btnRunBenchmark.Enabled = true;
            _btnProvePc.Enabled = true;
        }
    }

    public void AppendLabLog(string line) => _txtLabConsole.AppendText($"[{DateTime.Now:HH:mm:ss}] {line}{Environment.NewLine}");

    private void LoadInitialHistoryIntoFeed()
    {
        foreach (var rec in _host.History.GetAll().TakeLast(40))
            PrependLiveActionRow(rec);
    }

    public void PrependLiveActionRow(ActionRecord record)
    {
        _gridLiveActions.Rows.Insert(
            0,
            record.TimestampUtc.ToLocalTime().ToString("HH:mm:ss"),
            record.Summary,
            record.Reason);

        var row = _gridLiveActions.Rows[0];
        row.Tag = record;
        row.Cells[1].Style.ForeColor = GetActionColor(record);

        while (_gridLiveActions.Rows.Count > 50)
            _gridLiveActions.Rows.RemoveAt(_gridLiveActions.Rows.Count - 1);

        _lblActionFooterCount.Text = $"Showing latest {_gridLiveActions.Rows.Count} actions";
    }

    public void ApplyThemePreference(bool lightTheme)
    {
        DarkTheme.SetLightMode(lightTheme);
        if (IsHandleCreated)
            DarkTheme.ApplyNativeDarkTitleBar(Handle, !lightTheme);

        BackColor = DarkTheme.BgCanvas;
        ForeColor = DarkTheme.TextPrimary;
        _headerPanel.BackColor = DarkTheme.BgHeader;
        _sidebarPanel.BackColor = DarkTheme.BgSidebar;
        _contentHost.BackColor = DarkTheme.BgCanvas;
        _actionFooterPanel.BackColor = DarkTheme.BgCard;
        _lnkFullHistory.LinkColor = DarkTheme.SkyCyan;
        _lnkFullHistory.ActiveLinkColor = DarkTheme.TextPrimary;

        ApplyThemeToControlsRecursive(_headerPanel);
        ApplyThemeToControlsRecursive(_sidebarPanel);

        foreach (var gc in _glassCards)
            gc.RefreshTheme();

        foreach (var page in _pages)
        {
            page.BackColor = DarkTheme.BgCanvas;
            ApplyThemeToControlsRecursive(page);
        }

        SelectPage(_activePageIndex);
        if (_host.LatestState is not null)
            RenderTickState(_host.LatestState);

        Invalidate(true);
    }

    private static void ApplyThemeToControlsRecursive(Control parent)
    {
        foreach (Control c in parent.Controls)
        {
            if (c is DataGridView grid)
                DarkTheme.ApplyThemeToGrid(grid);
            else if (c is SearchBoxControl sb)
                sb.RefreshTheme();
            else if (c is TableLayoutPanel tlp && tlp.BackColor != Color.Transparent)
                tlp.BackColor = Equals(tlp.Tag, "card") ? DarkTheme.BgCard : DarkTheme.BgCanvas;
            else if (c is FlowLayoutPanel flp && flp.BackColor != Color.Transparent)
                flp.BackColor = DarkTheme.BgCard;
            else if (c is Panel p && Equals(p.Tag, "card"))
                p.BackColor = DarkTheme.BgCard;
            else if (c is Panel pIn && Equals(pIn.Tag, "input"))
                pIn.BackColor = DarkTheme.BgInput;
            else if (c is Label lbl)
            {
                string? tag = lbl.Tag as string;
                if (tag == "secondary") lbl.ForeColor = DarkTheme.TextSecondary;
                else if (tag != "semantic") lbl.ForeColor = DarkTheme.TextPrimary;
            }
            else if (c is TextBox tb && tb.Parent is not SearchBoxControl)
            {
                tb.BackColor = DarkTheme.BgInput;
                tb.ForeColor = DarkTheme.TextPrimary;
            }
            else if (c is ListBox lb)
            {
                lb.BackColor = DarkTheme.BgInput;
                lb.ForeColor = DarkTheme.TextPrimary;
            }
            else if (c is NumericUpDown num)
            {
                num.BackColor = DarkTheme.BgInput;
                num.ForeColor = DarkTheme.TextPrimary;
            }
            else if (c is ComboBox cmb)
            {
                cmb.BackColor = DarkTheme.BgInput;
                cmb.ForeColor = DarkTheme.TextPrimary;
            }
            else if (c is CheckBox chk)
            {
                chk.ForeColor = DarkTheme.TextPrimary;
            }
            else if (c is SparklineMetricCard card)
            {
                card.Invalidate();
            }

            if (c.HasChildren)
                ApplyThemeToControlsRecursive(c);
        }
    }

    private static void PaintCanvasGradient(Graphics g, Rectangle rect)
    {
        if (rect.Width <= 0 || rect.Height <= 0) return;
        using var baseBrush = new LinearGradientBrush(rect, DarkTheme.BgCanvas, DarkTheme.BgCanvasBottom, 35f);
        g.FillRectangle(baseBrush, rect);

        if (!DarkTheme.IsLight)
        {
            // Soft diagonal indigo glow matching the midnight glass aesthetic
            using var path = new GraphicsPath();
            path.AddEllipse(-rect.Width / 4, -rect.Height / 4, rect.Width, rect.Height);
            using var pgb = new PathGradientBrush(path)
            {
                CenterColor = Color.FromArgb(24, 59, 130, 246),
                SurroundColors = [Color.Transparent]
            };
            g.FillEllipse(pgb, -rect.Width / 4, -rect.Height / 4, rect.Width, rect.Height);
        }
    }

    private static void PaintHeaderBackground(Graphics g, Rectangle rect)
    {
        if (rect.Width <= 0 || rect.Height <= 0) return;
        using var bg = new LinearGradientBrush(rect, DarkTheme.BgHeader, DarkTheme.BgCanvas, LinearGradientMode.Vertical);
        g.FillRectangle(bg, rect);
        using var div = new Pen(DarkTheme.GridLine, 1f);
        g.DrawLine(div, 0, rect.Bottom - 1, rect.Right, rect.Bottom - 1);
    }

    private static void PaintSidebarBackground(Graphics g, Rectangle rect)
    {
        if (rect.Width <= 0 || rect.Height <= 0) return;
        using var bg = new LinearGradientBrush(rect, DarkTheme.BgSidebar, DarkTheme.BgCanvasBottom, LinearGradientMode.Vertical);
        g.FillRectangle(bg, rect);
        using var div = new Pen(DarkTheme.GridLine, 1f);
        g.DrawLine(div, rect.Right - 1, 0, rect.Right - 1, rect.Bottom);
    }

    private static void PaintPanicCard(Graphics g, Rectangle rect)
    {
        if (rect.Width <= 10 || rect.Height <= 10) return;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        var r = new Rectangle(0, 0, rect.Width - 1, rect.Height - 1);
        using var path = DarkTheme.CreateRoundedRect(r, 10);
        using var bg = new SolidBrush(DarkTheme.BlendColor(DarkTheme.BgCard, DarkTheme.Amber, DarkTheme.IsLight ? 0.08 : 0.10));
        using var pen = new Pen(DarkTheme.BlendColor(DarkTheme.BorderSubtle, DarkTheme.Amber, 0.35), 1f);
        g.FillPath(bg, path);
        g.DrawPath(pen, path);

        VectorIcons.DrawGlyph(g, AppGlyph.Bolt, new RectangleF(10, 11, 14, 14), DarkTheme.Amber, 1.5f);
        TextRenderer.DrawText(g, "Panic Stop:", DarkTheme.FontBodyBold, new Point(28, 9), DarkTheme.TextPrimary, TextFormatFlags.NoPrefix);
        TextRenderer.DrawText(g, "Ctrl + Alt + Shift + F", DarkTheme.FontSmall, new Point(12, 30), DarkTheme.TextSecondary, TextFormatFlags.NoPrefix);
        TextRenderer.DrawText(g, "Tabs: Ctrl+1-6 | Restore: Ctrl+R", DarkTheme.FontSmall, new Point(12, 46), DarkTheme.TextMuted, TextFormatFlags.NoPrefix);
    }

    private GlassCardPanel CreateGlassCard(string title, AppGlyph glyph, string? subtitle = null, Color? accent = null)
    {
        var card = new GlassCardPanel(title, glyph, subtitle, accent);
        _glassCards.Add(card);
        return card;
    }

    private static Color GetActionColor(ActionRecord record)
    {
        if (record.IsDryRun) return DarkTheme.SkyCyan;
        return record.Kind switch
        {
            ActionKind.HangDetected or ActionKind.RescueSuspend => DarkTheme.CoralRed,
            ActionKind.ThrottleStage1 or ActionKind.ThrottleStage2 or ActionKind.ThrottleStage3 => DarkTheme.Amber,
            ActionKind.RestoreAll or ActionKind.RestoreProcess or ActionKind.WatchdogRecovery or ActionKind.UserUndo => DarkTheme.Emerald,
            ActionKind.ForegroundBoost => DarkTheme.SkyCyan,
            _ => DarkTheme.TextPrimary
        };
    }

    private static void DisableMnemonicsRecursive(Control root)
    {
        foreach (Control c in root.Controls)
        {
            switch (c)
            {
                case Label lbl: lbl.UseMnemonic = false; break;
                case Button btn: btn.UseMnemonic = false; break;
                case CheckBox chk: chk.UseMnemonic = false; break;
            }
            if (c.HasChildren)
                DisableMnemonicsRecursive(c);
        }
    }

    private void SyncControlsFromConfig()
    {
        _suppressControlEvents = true;
        try
        {
            var cfg = _host.ConfigStore.Current;
            _cmbGlobalMode.SelectedIndex = (int)cfg.GlobalMode;
            _chkPause.Checked = _host.IsPaused;
            _chkDryRun.Checked = cfg.DryRun;
            _chkFgBoost.Checked = cfg.EnableForegroundBoost;

            _numCpuAlert.Value = ClampDec(cfg.Thresholds.CpuAlertPercent, _numCpuAlert);
            _numRamAlert.Value = ClampDec(cfg.Thresholds.MinAvailableRamPercent, _numRamAlert);
            _numOvershootAlert.Value = ClampDec(cfg.Thresholds.MaxOvershootMs, _numOvershootAlert);
            _numSustainSec.Value = ClampDec(cfg.Thresholds.SustainedAlertSeconds, _numSustainSec);
            _numCalmRestoreSec.Value = ClampDec(cfg.Thresholds.CalmRestoreSeconds, _numCalmRestoreSec);
            _numHogCpuPct.Value = ClampDec(cfg.Thresholds.BackgroundHogCpuPercent, _numHogCpuPct);

            _chkAutoStart.Checked = UserStartupManager.IsEnabled() || cfg.AutoStartWithWindows;
            _chkAutoCrashRestart.Checked = cfg.AutoRestartAfterCrash;
            _chkAutoContext.Checked = cfg.AutoContextModes;
            _chkPanicHotkey.Checked = cfg.PanicHotkeyEnabled;
            _chkToasts.Checked = cfg.ToastsEnabled;
            _chkQuietHours.Checked = cfg.QuietHoursEnabled;
            _chkLearningMode.Checked = cfg.LearningModeEnabled;
            _chkLightTheme.Checked = cfg.LightTheme;

            RefreshProfilesGrid();
        }
        finally
        {
            _suppressControlEvents = false;
        }
    }

    private void BeginInvokeSafe(Action action)
    {
        if (IsDisposed || !IsHandleCreated) return;
        try { BeginInvoke(action); } catch { }
    }

    private static string FormatRoleBadge(ProcessSample p) => p.RoleState switch
    {
        ProcessRoleState.SuspendedRescue => "Suspended",
        ProcessRoleState.ThrottledStage3 => "Stage 3 (1 Core)",
        ProcessRoleState.ThrottledStage2 => "Stage 2 (Mem)",
        ProcessRoleState.ThrottledStage1 => "Stage 1 (EcoQoS)",
        ProcessRoleState.HeadroomLimited => "Headroom",
        ProcessRoleState.ForegroundBoosted => "FG Boosted",
        ProcessRoleState.Foreground => "Foreground",
        ProcessRoleState.Ignored => "Ignored",
        ProcessRoleState.Protected => "Protected",
        _ => "Normal"
    };

    private static CheckBox CreateHeaderCheck(string text) => new()
    {
        Text = text,
        AutoSize = true,
        ForeColor = DarkTheme.TextPrimary,
        Font = DarkTheme.FontBody,
        Margin = new Padding(6, 7, 4, 0),
        Cursor = Cursors.Hand
    };

    private static CheckBox CreateSettingsCheck(string text) => new()
    {
        Text = text,
        AutoSize = true,
        ForeColor = DarkTheme.TextPrimary,
        Font = DarkTheme.FontBody,
        Margin = new Padding(4, 5, 4, 5),
        Cursor = Cursors.Hand
    };

    private static NumericUpDown CreateNumeric(decimal val, decimal min, decimal max, int decimals, int width = 85) => new()
    {
        Minimum = min,
        Maximum = max,
        DecimalPlaces = decimals,
        Value = Math.Clamp(val, min, max),
        Width = width,
        BackColor = DarkTheme.BgInput,
        ForeColor = DarkTheme.TextPrimary,
        BorderStyle = BorderStyle.FixedSingle
    };

    private static void AddThresholdRow(TableLayoutPanel table, int row, string label, NumericUpDown control)
    {
        table.RowStyles.Add(new RowStyle(SizeType.Absolute, 34f));
        table.Controls.Add(new Label
        {
            Text = label,
            ForeColor = DarkTheme.TextPrimary,
            AutoSize = true,
            Margin = new Padding(3, 6, 3, 3)
        }, 0, row);
        control.Margin = new Padding(3, 3, 3, 3);
        table.Controls.Add(control, 1, row);
    }

    private static decimal ClampDec(double v, NumericUpDown num) => Math.Clamp((decimal)v, num.Minimum, num.Maximum);
    private static string Truncate(string s, int max) => s.Length <= max ? s : s[..(max - 1)] + "…";
}
