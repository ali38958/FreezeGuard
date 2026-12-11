using System.Diagnostics;
using System.Drawing;
using System.Windows.Forms;
using FreezeGuard.Core.Configuration;
using FreezeGuard.Core.Contracts;
using FreezeGuard.Engine;
using FreezeGuard.Simulators;

namespace FreezeGuard.App.UI;

/// <summary>
/// Member 4: Modern Dark Fluent Telemetry Dashboard with 5 integrated views:
/// 1) Live Monitor, 2) Hang Doctor &amp; Rescue, 3) Profiles &amp; Thresholds, 4) History &amp; CSV Export, 5) Test Lab &amp; Benchmark.
/// Automatically skips all GDI/grid updates when hidden to the system tray for near-zero guardian CPU overhead.
/// </summary>
internal sealed class MainDashboardForm : Form
{
    private readonly FreezeGuardHost _host;
    private readonly Action _requestFullExit;
    private readonly List<Process> _launchedTools = [];

    // Header controls
    private Label _lblStatePill = null!;
    private ComboBox _cmbGlobalMode = null!;
    private CheckBox _chkPause = null!;
    private CheckBox _chkDryRun = null!;
    private CheckBox _chkFgBoost = null!;
    private Button _btnRestoreAll = null!;

    // Dynamic contextual banners
    private Panel _bannerHeadroom = null!;
    private Label _lblHeadroomText = null!;
    private Panel _bannerRescue = null!;
    private Label _lblRescueText = null!;

    // Sidebar navigation & pages
    private readonly Button[] _navButtons = new Button[5];
    private readonly Panel[] _pages = new Panel[5];
    private int _activePageIndex;
    private bool _suppressControlEvents;

    // Page 0: Live Monitor
    private SparklineMetricCard _cardCpu = null!;
    private SparklineMetricCard _cardRam = null!;
    private SparklineMetricCard _cardOvershoot = null!;
    private SparklineMetricCard _cardMitigations = null!;
    private DataGridView _gridProcesses = null!;
    private ListView _listLiveActions = null!;

    // Page 1: Hang Doctor & Rescue
    private DataGridView _gridHangs = null!;
    private Label _lblHangBadge = null!;
    private TextBox _txtHangEvidence = null!;
    private CheckedListBox _chkRescueCandidates = null!;
    private NumericUpDown _numRescueSeconds = null!;
    private readonly List<ProcessSample> _rescueCandidateBacking = [];
    private IReadOnlyList<HangDiagnosis> _latestHangs = [];

    // Page 2: Profiles & Thresholds
    private ComboBox _cmbRunningApps = null!;
    private ComboBox _cmbProfileChoice = null!;
    private DataGridView _gridProfiles = null!;
    private NumericUpDown _numCpuAlert = null!;
    private NumericUpDown _numRamAlert = null!;
    private NumericUpDown _numOvershootAlert = null!;
    private NumericUpDown _numSustainSec = null!;
    private NumericUpDown _numCalmRestoreSec = null!;
    private NumericUpDown _numHogCpuPct = null!;

    // Page 3: History & Timeline
    private Label _lblHistoryStats = null!;
    private ComboBox _cmbHistoryFilter = null!;
    private DataGridView _gridHistory = null!;

    // Page 4: Test Lab & Benchmark
    private NumericUpDown _numCpuBombThreads = null!;
    private NumericUpDown _numCpuBombSec = null!;
    private NumericUpDown _numMemBombMb = null!;
    private NumericUpDown _numMemBombSec = null!;
    private Button _btnRunBenchmark = null!;
    private TextBox _txtLabConsole = null!;

    public bool AllowTrueClose { get; set; }

    public MainDashboardForm(FreezeGuardHost host, Action requestFullExit)
    {
        _host = host;
        _requestFullExit = requestFullExit;

        Text = "FreezeGuard — Windows Responsiveness Guardian";
        Size = new Size(1280, 810);
        MinimumSize = new Size(1060, 690);
        StartPosition = FormStartPosition.CenterScreen;
        BackColor = DarkTheme.BgCanvas;
        ForeColor = DarkTheme.TextPrimary;
        Font = DarkTheme.FontBody;
        Icon = TrayIconFactory.CreateShieldTrayIcon(DarkTheme.Emerald, isDryRun: false);

        DarkTheme.EnableDoubleBuffering(this);
        InitializeLayout();

        _host.StateUpdated += OnHostStateUpdated;
        _host.ActionLogged += OnHostActionLogged;
        _host.ConfigStore.ConfigChanged += _ => BeginInvokeSafe(SyncControlsFromConfig);

        SyncControlsFromConfig();
        LoadInitialHistoryIntoFeed();
        SelectPage(0);
    }

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        DarkTheme.ApplyNativeDarkTitleBar(Handle);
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

    private void InitializeLayout()
    {
        // 1. Top Command Header
        var header = new Panel
        {
            Dock = DockStyle.Top,
            Height = 60,
            BackColor = DarkTheme.BgHeader,
            Padding = new Padding(18, 10, 18, 10)
        };

        var lblBrand = new Label
        {
            Text = "FREEZEGUARD",
            Font = DarkTheme.FontTitle,
            ForeColor = DarkTheme.TextPrimary,
            Location = new Point(18, 16),
            AutoSize = true
        };

        _lblStatePill = new Label
        {
            Text = "● CALM • 2000 ms",
            Font = DarkTheme.FontBodyBold,
            ForeColor = DarkTheme.Emerald,
            BackColor = Color.FromArgb(20, 46, 42),
            TextAlign = ContentAlignment.MiddleCenter,
            Location = new Point(178, 15),
            Size = new Size(172, 30)
        };

        // Right-aligned header controls panel
        var headerRight = new FlowLayoutPanel
        {
            Dock = DockStyle.Right,
            AutoSize = true,
            FlowDirection = FlowDirection.LeftToRight,
            WrapContents = false,
            Padding = new Padding(0, 3, 0, 0),
            BackColor = Color.Transparent
        };

        var lblMode = new Label
        {
            Text = "Mode:",
            ForeColor = DarkTheme.TextSecondary,
            AutoSize = true,
            Margin = new Padding(6, 8, 4, 0)
        };

        _cmbGlobalMode = new ComboBox
        {
            DropDownStyle = ComboBoxStyle.DropDownList,
            Width = 112,
            BackColor = DarkTheme.BgCardElevated,
            ForeColor = DarkTheme.TextPrimary,
            FlatStyle = FlatStyle.Flat,
            Margin = new Padding(0, 4, 14, 0)
        };
        _cmbGlobalMode.Items.AddRange(["Light", "Balanced", "Aggressive"]);
        _cmbGlobalMode.SelectedIndexChanged += (_, _) =>
        {
            if (_suppressControlEvents || _cmbGlobalMode.SelectedIndex < 0) return;
            _host.SetGlobalMode((GlobalGuardMode)_cmbGlobalMode.SelectedIndex);
        };

        _chkPause = CreateHeaderCheck("Pause");
        _chkPause.CheckedChanged += (_, _) =>
        {
            if (_suppressControlEvents) return;
            _host.SetPaused(_chkPause.Checked);
        };

        _chkDryRun = CreateHeaderCheck("Dry-Run");
        _chkDryRun.CheckedChanged += (_, _) =>
        {
            if (_suppressControlEvents) return;
            _host.SetDryRun(_chkDryRun.Checked);
        };

        _chkFgBoost = CreateHeaderCheck("Foreground Boost");
        _chkFgBoost.CheckedChanged += (_, _) =>
        {
            if (_suppressControlEvents) return;
            _host.SetForegroundBoost(_chkFgBoost.Checked);
        };

        _btnRestoreAll = DarkTheme.CreateButton("Restore All (0)", Color.FromArgb(51, 65, 85), width: 145, height: 32);
        _btnRestoreAll.Margin = new Padding(12, 1, 0, 0);
        _btnRestoreAll.Click += (_, _) => _host.RestoreAllNow("User clicked Restore All in Dashboard");

        headerRight.Controls.AddRange([lblMode, _cmbGlobalMode, _chkPause, _chkDryRun, _chkFgBoost, _btnRestoreAll]);
        header.Controls.AddRange([headerRight, lblBrand, _lblStatePill]);

        // 2. Dynamic Headroom Banner (hidden unless active foreground app saturates CPU)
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
            Text = "Active foreground app is saturating the CPU. Leave 1 logical core free for Windows?",
            ForeColor = Color.FromArgb(254, 243, 199),
            Font = DarkTheme.FontBodyBold,
            AutoSize = true,
            Location = new Point(18, 12)
        };
        var btnApproveHeadroom = DarkTheme.CreateButton("Leave 1 Core Free", DarkTheme.Amber, 150, 30);
        btnApproveHeadroom.Dock = DockStyle.Right;
        btnApproveHeadroom.Click += (_, _) =>
        {
            _host.ApproveHeadroomForCurrentSaturator();
            _bannerHeadroom.Visible = false;
        };
        var btnDismissHeadroom = DarkTheme.CreateButton("Dismiss", Color.FromArgb(71, 85, 105), 90, 30);
        btnDismissHeadroom.Dock = DockStyle.Right;
        btnDismissHeadroom.Click += (_, _) =>
        {
            _host.DismissHeadroomForCurrentSaturator();
            _bannerHeadroom.Visible = false;
        };
        _bannerHeadroom.Controls.AddRange([_lblHeadroomText, btnDismissHeadroom, btnApproveHeadroom]);

        // 3. Dynamic Rescue Countdown Banner (hidden unless Rescue suspension is active)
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
            Font = DarkTheme.FontBodyBold,
            AutoSize = true,
            Location = new Point(18, 12)
        };
        var btnResumeNow = DarkTheme.CreateButton("Resume Immediately", DarkTheme.CoralRed, 175, 30);
        btnResumeNow.Dock = DockStyle.Right;
        btnResumeNow.Click += (_, _) => _host.ResumeRescueNow();
        _bannerRescue.Controls.AddRange([_lblRescueText, btnResumeNow]);

        // 4. Left Navigation Sidebar
        var sidebar = new Panel
        {
            Dock = DockStyle.Left,
            Width = 215,
            BackColor = DarkTheme.BgSidebar,
            Padding = new Padding(12, 16, 12, 16)
        };

        string[] navTitles =
        [
            "Live Monitor",
            "Hang Doctor & Rescue",
            "Profiles & Thresholds",
            "History & Timeline",
            "Test Lab & Benchmark"
        ];

        for (int i = 0; i < navTitles.Length; i++)
        {
            int pageIdx = i;
            var btn = new Button
            {
                Text = "  " + navTitles[i],
                TextAlign = ContentAlignment.MiddleLeft,
                Size = new Size(191, 40),
                Location = new Point(12, 16 + i * 46),
                FlatStyle = FlatStyle.Flat,
                Font = DarkTheme.FontBodyBold,
                ForeColor = DarkTheme.TextSecondary,
                BackColor = DarkTheme.BgSidebar,
                Cursor = Cursors.Hand
            };
            btn.FlatAppearance.BorderSize = 0;
            btn.Click += (_, _) => SelectPage(pageIdx);
            _navButtons[i] = btn;
            sidebar.Controls.Add(btn);
        }

        var btnMinimizeTray = DarkTheme.CreateButton("Hide to Tray", Color.FromArgb(38, 50, 68), 191, 34);
        btnMinimizeTray.Anchor = AnchorStyles.Bottom | AnchorStyles.Left;
        btnMinimizeTray.Location = new Point(12, sidebar.Height - 92);
        btnMinimizeTray.Click += (_, _) => Hide();

        var btnExitRestore = DarkTheme.CreateButton("Exit & Restore All", Color.FromArgb(153, 27, 27), 191, 34);
        btnExitRestore.Anchor = AnchorStyles.Bottom | AnchorStyles.Left;
        btnExitRestore.Location = new Point(12, sidebar.Height - 50);
        btnExitRestore.Click += (_, _) => _requestFullExit();

        sidebar.Controls.AddRange([btnMinimizeTray, btnExitRestore]);

        // 5. Main Content Host
        var contentHost = new Panel
        {
            Dock = DockStyle.Fill,
            BackColor = DarkTheme.BgCanvas,
            Padding = new Padding(14)
        };

        _pages[0] = BuildLiveMonitorPage();
        _pages[1] = BuildHangDoctorPage();
        _pages[2] = BuildProfilesAndThresholdsPage();
        _pages[3] = BuildHistoryPage();
        _pages[4] = BuildTestLabPage();

        foreach (var page in _pages)
        {
            page.Dock = DockStyle.Fill;
            page.Visible = false;
            contentHost.Controls.Add(page);
        }

        Controls.Add(contentHost);
        Controls.Add(sidebar);
        Controls.Add(_bannerRescue);
        Controls.Add(_bannerHeadroom);
        Controls.Add(header);
    }

    private Panel BuildLiveMonitorPage()
    {
        var page = new Panel { BackColor = DarkTheme.BgCanvas };

        // Top 4 Sparkline Metric Cards
        var cardsRow = new TableLayoutPanel
        {
            Dock = DockStyle.Top,
            Height = 136,
            ColumnCount = 4,
            RowCount = 1,
            BackColor = DarkTheme.BgCanvas
        };
        for (int c = 0; c < 4; c++)
            cardsRow.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 25f));

        _cardCpu = new SparklineMetricCard
        {
            Dock = DockStyle.Fill,
            MetricTitle = "TOTAL CPU LOAD",
            MaxScaleValue = 100.0,
            ThresholdLineValue = 85.0
        };
        _cardRam = new SparklineMetricCard
        {
            Dock = DockStyle.Fill,
            MetricTitle = "AVAILABLE PHYSICAL RAM",
            MaxScaleValue = 100.0,
            ThresholdLineValue = 15.0
        };
        _cardOvershoot = new SparklineMetricCard
        {
            Dock = DockStyle.Fill,
            MetricTitle = "SCHEDULER OVERSHOOT (50ms PROBE)",
            AutoScaleMax = true,
            ThresholdLineValue = 50.0
        };
        _cardMitigations = new SparklineMetricCard
        {
            Dock = DockStyle.Fill,
            MetricTitle = "ACTIVE MITIGATIONS & FOREGROUND",
            AutoScaleMax = true
        };

        cardsRow.Controls.Add(_cardCpu, 0, 0);
        cardsRow.Controls.Add(_cardRam, 1, 0);
        cardsRow.Controls.Add(_cardOvershoot, 2, 0);
        cardsRow.Controls.Add(_cardMitigations, 3, 0);

        // Bottom split: Left = Live Processes, Right = Live Action Log with Reason
        var split = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 2,
            RowCount = 1,
            Padding = new Padding(0, 8, 0, 0)
        };
        split.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 58f));
        split.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 42f));

        // Left Card: Top Processes
        var leftCard = CreateSectionCard("TOP ACTIVE PROCESSES (RIGHT-CLICK TO ASSIGN PROFILE)", out var leftBody);
        _gridProcesses = DarkTheme.CreateDarkGrid();
        _gridProcesses.Columns.Add(new DataGridViewTextBoxColumn { Name = "Pid", HeaderText = "PID", FillWeight = 13 });
        _gridProcesses.Columns.Add(new DataGridViewTextBoxColumn { Name = "Name", HeaderText = "Process", FillWeight = 33 });
        _gridProcesses.Columns.Add(new DataGridViewTextBoxColumn { Name = "State", HeaderText = "Guard Status", FillWeight = 24 });
        _gridProcesses.Columns.Add(new DataGridViewTextBoxColumn { Name = "Cpu", HeaderText = "CPU %", FillWeight = 13 });
        _gridProcesses.Columns.Add(new DataGridViewTextBoxColumn { Name = "Ram", HeaderText = "RAM (MB)", FillWeight = 17 });

        // Quick right-click context menu on Processes grid for App Profiles
        var procMenu = new ContextMenuStrip
        {
            BackColor = DarkTheme.BgCardElevated,
            ForeColor = DarkTheme.TextPrimary
        };
        foreach (var mode in Enum.GetValues<AppProfileMode>())
        {
            var captured = mode;
            var item = new ToolStripMenuItem($"Set Profile: {captured}") { ForeColor = DarkTheme.TextPrimary };
            item.Click += (_, _) =>
            {
                if (_gridProcesses.SelectedRows.Count == 0) return;
                string? rawName = _gridProcesses.SelectedRows[0].Tag as string;
                if (!string.IsNullOrWhiteSpace(rawName))
                    _host.SetAppProfile(rawName, captured);
            };
            procMenu.Items.Add(item);
        }
        _gridProcesses.ContextMenuStrip = procMenu;
        leftBody.Controls.Add(_gridProcesses);

        // Right Card: Live Action Stream
        var rightCard = CreateSectionCard("LIVE GUARDIAN ACTION LOG (WITH REASON)", out var rightBody);
        _listLiveActions = new ListView
        {
            Dock = DockStyle.Fill,
            View = View.Details,
            FullRowSelect = true,
            BackColor = DarkTheme.BgCard,
            ForeColor = DarkTheme.TextPrimary,
            BorderStyle = BorderStyle.None,
            HeaderStyle = ColumnHeaderStyle.Nonclickable,
            Font = DarkTheme.FontBody
        };
        DarkTheme.EnableDoubleBuffering(_listLiveActions);
        _listLiveActions.Columns.Add("Time", 72);
        _listLiveActions.Columns.Add("Action", 195);
        _listLiveActions.Columns.Add("Reason & Evidence", 360);
        rightBody.Controls.Add(_listLiveActions);

        split.Controls.Add(leftCard, 0, 0);
        split.Controls.Add(rightCard, 1, 0);

        page.Controls.Add(split);
        page.Controls.Add(cardsRow);
        return page;
    }

    private Panel BuildHangDoctorPage()
    {
        var page = new Panel { BackColor = DarkTheme.BgCanvas };

        var layout = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            RowCount = 2,
            ColumnCount = 2
        };
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 45f));
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 55f));
        layout.RowStyles.Add(new RowStyle(SizeType.Percent, 58f));
        layout.RowStyles.Add(new RowStyle(SizeType.Percent, 42f));

        // Top-Left: Detected "Not Responding" Windows
        var hangsCard = CreateSectionCard("DETECTED 'NOT RESPONDING' WINDOWS", out var hangsBody);
        _gridHangs = DarkTheme.CreateDarkGrid();
        _gridHangs.Columns.Add(new DataGridViewTextBoxColumn { Name = "Pid", HeaderText = "PID", FillWeight = 16 });
        _gridHangs.Columns.Add(new DataGridViewTextBoxColumn { Name = "Title", HeaderText = "Hung Window", FillWeight = 44 });
        _gridHangs.Columns.Add(new DataGridViewTextBoxColumn { Name = "Label", HeaderText = "Diagnosis", FillWeight = 40 });
        _gridHangs.SelectionChanged += (_, _) => RenderSelectedHangEvidence();
        hangsBody.Controls.Add(_gridHangs);

        // Top-Right: Wait Chain Traversal (WCT) & Evidence Inspector
        var evCard = CreateSectionCard("WAIT CHAIN TRAVERSAL (WCT) & OS EVIDENCE", out var evBody);
        _lblHangBadge = new Label
        {
            Dock = DockStyle.Top,
            Height = 36,
            Text = "No hung windows currently detected — Desktop message pumps healthy",
            Font = DarkTheme.FontSection,
            ForeColor = DarkTheme.Emerald,
            Padding = new Padding(4, 6, 4, 4)
        };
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
            Text = "Tip: Open 'Test Lab & Benchmark' to launch HangSim (Busy / Disk) or DeadlockSim (Win32 Mutexes) and watch Hang Doctor inspect the live kernel Wait Chain here."
        };
        evBody.Controls.Add(_txtHangEvidence);
        evBody.Controls.Add(_lblHangBadge);

        // Bottom (Spans 2 columns): User-Approved Rescue Panel
        var rescueCard = CreateSectionCard("RESCUE BUTTON — USER-APPROVED TEMPORARY HOG SUSPENSION (MAX 30s, AUTO-RESUME)", out var rescueBody);
        layout.SetColumnSpan(rescueCard, 2);

        var rescueSplit = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 1 };
        rescueSplit.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 65f));
        rescueSplit.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 35f));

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
            Padding = new Padding(12, 4, 4, 4)
        };

        var lblRescueNote = new Label
        {
            Text = "Protected OS processes and the active foreground app are automatically excluded. Every suspension is journaled before execution and guaranteed to auto-resume within <= 30 s (even if FreezeGuard is force-killed).",
            Size = new Size(360, 74),
            ForeColor = DarkTheme.TextSecondary,
            Font = DarkTheme.FontSmall
        };

        var durationFlow = new FlowLayoutPanel { AutoSize = true, FlowDirection = FlowDirection.LeftToRight };
        durationFlow.Controls.Add(new Label { Text = "Max Suspend (s):", AutoSize = true, ForeColor = DarkTheme.TextSecondary, Margin = new Padding(0, 6, 8, 0) });
        _numRescueSeconds = CreateNumeric(15, 5, 30, 0);
        durationFlow.Controls.Add(_numRescueSeconds);

        var btnRefreshHogs = DarkTheme.CreateButton("Refresh Candidate Hogs", Color.FromArgb(51, 65, 85), 210, 32);
        btnRefreshHogs.Margin = new Padding(0, 8, 0, 6);
        btnRefreshHogs.Click += (_, _) => PopulateRescueCandidates();

        var btnExecuteRescue = DarkTheme.CreateButton("Rescue: Suspend Selected Hogs", DarkTheme.CoralRed, 255, 36);
        btnExecuteRescue.Margin = new Padding(0, 4, 0, 6);
        btnExecuteRescue.Click += (_, _) => ExecuteSelectedRescue();

        var btnResumeRescue = DarkTheme.CreateButton("Resume Suspended Now", DarkTheme.Emerald, 210, 32);
        btnResumeRescue.Click += (_, _) => _host.ResumeRescueNow();

        rescueActionsPanel.Controls.AddRange([lblRescueNote, durationFlow, btnRefreshHogs, btnExecuteRescue, btnResumeRescue]);
        rescueSplit.Controls.Add(_chkRescueCandidates, 0, 0);
        rescueSplit.Controls.Add(rescueActionsPanel, 1, 0);
        rescueBody.Controls.Add(rescueSplit);

        layout.Controls.Add(hangsCard, 0, 0);
        layout.Controls.Add(evCard, 1, 0);
        layout.Controls.Add(rescueCard, 0, 1);

        page.Controls.Add(layout);
        return page;
    }

    private Panel BuildProfilesAndThresholdsPage()
    {
        var page = new Panel { BackColor = DarkTheme.BgCanvas };
        var split = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 1 };
        split.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 54f));
        split.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 46f));

        // Left: App Profiles
        var profCard = CreateSectionCard("PER-APP PROFILES (BOOST / NORMAL / RESTRAIN / IGNORE)", out var profBody);
        var topBar = new FlowLayoutPanel
        {
            Dock = DockStyle.Top,
            Height = 44,
            FlowDirection = FlowDirection.LeftToRight,
            WrapContents = false,
            Padding = new Padding(0, 4, 0, 4)
        };

        _cmbRunningApps = new ComboBox
        {
            Width = 210,
            BackColor = DarkTheme.BgInput,
            ForeColor = DarkTheme.TextPrimary,
            Margin = new Padding(0, 3, 8, 0)
        };

        _cmbProfileChoice = new ComboBox
        {
            DropDownStyle = ComboBoxStyle.DropDownList,
            Width = 115,
            BackColor = DarkTheme.BgInput,
            ForeColor = DarkTheme.TextPrimary,
            Margin = new Padding(0, 3, 8, 0)
        };
        _cmbProfileChoice.Items.AddRange(["Normal", "Boost", "Restrain", "Ignore"]);
        _cmbProfileChoice.SelectedIndex = 1;

        var btnSaveProfile = DarkTheme.CreateButton("Apply Profile", DarkTheme.Indigo, 120, 30);
        btnSaveProfile.Click += (_, _) =>
        {
            string app = _cmbRunningApps.Text.Trim();
            if (string.IsNullOrWhiteSpace(app) || _cmbProfileChoice.SelectedIndex < 0) return;
            _host.SetAppProfile(app, (AppProfileMode)_cmbProfileChoice.SelectedIndex);
            RefreshProfilesGrid();
        };

        var btnRefreshApps = DarkTheme.CreateButton("↻", Color.FromArgb(51, 65, 85), 36, 30);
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

        profBody.Controls.Add(_gridProfiles);
        profBody.Controls.Add(topBar);
        profBody.Controls.Add(btnRemoveProfile);

        // Right: Early Warning & Mitigation Thresholds (config.json)
        var threshCard = CreateSectionCard("EARLY WARNING & RESTORE THRESHOLDS (CONFIG.JSON)", out var threshBody);
        var formTable = new TableLayoutPanel
        {
            Dock = DockStyle.Top,
            Height = 290,
            ColumnCount = 2,
            RowCount = 7,
            Padding = new Padding(6)
        };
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

        var btnRow = new FlowLayoutPanel { Dock = DockStyle.Top, Height = 46, Padding = new Padding(6, 6, 0, 0) };
        var btnSaveThresh = DarkTheme.CreateButton("Save to config.json", DarkTheme.Emerald, 165, 34);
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

        var btnResetThresh = DarkTheme.CreateButton("Reset Spec Defaults", Color.FromArgb(71, 85, 105), 165, 34);
        btnResetThresh.Margin = new Padding(10, 0, 0, 0);
        btnResetThresh.Click += (_, _) =>
        {
            _host.ConfigStore.Update(c => c.Thresholds = new GuardThresholds());
            SyncControlsFromConfig();
        };

        btnRow.Controls.AddRange([btnSaveThresh, btnResetThresh]);
        threshBody.Controls.Add(btnRow);
        threshBody.Controls.Add(formTable);

        split.Controls.Add(profCard, 0, 0);
        split.Controls.Add(threshCard, 1, 0);
        page.Controls.Add(split);
        return page;
    }

    private Panel BuildHistoryPage()
    {
        var page = new Panel { BackColor = DarkTheme.BgCanvas };
        var card = CreateSectionCard("INCIDENT TIMELINE & AUDIT HISTORY (HISTORY.JSONL)", out var body);
        card.Dock = DockStyle.Fill;

        var toolbar = new Panel { Dock = DockStyle.Top, Height = 44, Padding = new Padding(0, 4, 0, 6) };
        _lblHistoryStats = new Label
        {
            Text = "Total Events: 0",
            ForeColor = DarkTheme.TextSecondary,
            Font = DarkTheme.FontBodyBold,
            AutoSize = true,
            Location = new Point(4, 11)
        };

        var rightTools = new FlowLayoutPanel
        {
            Dock = DockStyle.Right,
            AutoSize = true,
            FlowDirection = FlowDirection.LeftToRight,
            WrapContents = false
        };

        _cmbHistoryFilter = new ComboBox
        {
            DropDownStyle = ComboBoxStyle.DropDownList,
            Width = 175,
            BackColor = DarkTheme.BgInput,
            ForeColor = DarkTheme.TextPrimary,
            Margin = new Padding(0, 3, 10, 0)
        };
        _cmbHistoryFilter.Items.AddRange(["All Incidents & Actions", "Throttles & Boosts", "Hangs & Rescues", "Restores & Watchdog"]);
        _cmbHistoryFilter.SelectedIndex = 0;
        _cmbHistoryFilter.SelectedIndexChanged += (_, _) => RefreshHistoryGrid();

        var btnExportCsv = DarkTheme.CreateButton("Export Timeline to CSV", DarkTheme.Indigo, 185, 32);
        btnExportCsv.Click += (_, _) => ExportHistoryCsvDialog();

        rightTools.Controls.AddRange([_cmbHistoryFilter, btnExportCsv]);
        toolbar.Controls.AddRange([rightTools, _lblHistoryStats]);

        _gridHistory = DarkTheme.CreateDarkGrid();
        _gridHistory.Columns.Add(new DataGridViewTextBoxColumn { Name = "Time", HeaderText = "Local Time", FillWeight = 13 });
        _gridHistory.Columns.Add(new DataGridViewTextBoxColumn { Name = "Kind", HeaderText = "Event Type", FillWeight = 15 });
        _gridHistory.Columns.Add(new DataGridViewTextBoxColumn { Name = "Mode", HeaderText = "Mode", FillWeight = 9 });
        _gridHistory.Columns.Add(new DataGridViewTextBoxColumn { Name = "Proc", HeaderText = "Process (PID)", FillWeight = 17 });
        _gridHistory.Columns.Add(new DataGridViewTextBoxColumn { Name = "Summary", HeaderText = "Action Summary", FillWeight = 23 });
        _gridHistory.Columns.Add(new DataGridViewTextBoxColumn { Name = "Reason", HeaderText = "Trigger / Evidence", FillWeight = 23 });

        body.Controls.Add(_gridHistory);
        body.Controls.Add(toolbar);
        page.Controls.Add(card);
        return page;
    }

    private Panel BuildTestLabPage()
    {
        var page = new Panel { BackColor = DarkTheme.BgCanvas };
        var split = new TableLayoutPanel { Dock = DockStyle.Fill, RowCount = 2, ColumnCount = 1 };
        split.RowStyles.Add(new RowStyle(SizeType.Absolute, 275f));
        split.RowStyles.Add(new RowStyle(SizeType.Percent, 100f));

        // Top: 4 Simulator Cards Grid
        var simGrid = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 3, RowCount = 1 };
        simGrid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 33.3f));
        simGrid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 33.3f));
        simGrid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 33.4f));

        // Card A: CpuBomb & MemBomb
        var loadCard = CreateSectionCard("LOAD GENERATORS (CPUBOMB & MEMBOMB)", out var loadBody);
        var loadFlow = new FlowLayoutPanel { Dock = DockStyle.Fill, FlowDirection = FlowDirection.TopDown, WrapContents = false };

        var cpuRow = new FlowLayoutPanel { AutoSize = true };
        cpuRow.Controls.Add(new Label { Text = "Threads:", AutoSize = true, ForeColor = DarkTheme.TextSecondary, Margin = new Padding(0, 6, 4, 0) });
        _numCpuBombThreads = CreateNumeric(Environment.ProcessorCount, 1, 64, 0, width: 58);
        cpuRow.Controls.Add(_numCpuBombThreads);
        cpuRow.Controls.Add(new Label { Text = "Sec:", AutoSize = true, ForeColor = DarkTheme.TextSecondary, Margin = new Padding(6, 6, 4, 0) });
        _numCpuBombSec = CreateNumeric(35, 5, 180, 0, width: 58);
        cpuRow.Controls.Add(_numCpuBombSec);

        var btnCpuBomb = DarkTheme.CreateButton("Launch CpuBomb", DarkTheme.Amber, 250, 34);
        btnCpuBomb.Margin = new Padding(3, 4, 3, 12);
        btnCpuBomb.Click += (_, _) => LaunchChildTool($"--tool cpubomb --threads {(int)_numCpuBombThreads.Value} --seconds {(int)_numCpuBombSec.Value}");

        var memRow = new FlowLayoutPanel { AutoSize = true };
        memRow.Controls.Add(new Label { Text = "Cap MB:", AutoSize = true, ForeColor = DarkTheme.TextSecondary, Margin = new Padding(0, 6, 4, 0) });
        _numMemBombMb = CreateNumeric(512, 64, 8192, 0, width: 72);
        memRow.Controls.Add(_numMemBombMb);
        memRow.Controls.Add(new Label { Text = "Sec:", AutoSize = true, ForeColor = DarkTheme.TextSecondary, Margin = new Padding(6, 6, 4, 0) });
        _numMemBombSec = CreateNumeric(25, 5, 120, 0, width: 58);
        memRow.Controls.Add(_numMemBombSec);

        var btnMemBomb = DarkTheme.CreateButton("Launch MemBomb (Hard Cap)", DarkTheme.SkyCyan, 250, 34);
        btnMemBomb.ForeColor = Color.FromArgb(12, 18, 28);
        btnMemBomb.Click += (_, _) => LaunchChildTool($"--tool membomb --mb {(int)_numMemBombMb.Value} --seconds {(int)_numMemBombSec.Value}");

        loadFlow.Controls.AddRange([cpuRow, btnCpuBomb, memRow, btnMemBomb]);
        loadBody.Controls.Add(loadFlow);

        // Card B: HangSim & DeadlockSim
        var hangSimCard = CreateSectionCard("HANG DOCTOR TARGETS (HANGSIM & DEADLOCKSIM)", out var hangSimBody);
        var hangFlow = new FlowLayoutPanel { Dock = DockStyle.Fill, FlowDirection = FlowDirection.TopDown, WrapContents = false };

        var btnHangUi = DarkTheme.CreateButton("Open Interactive HangSim", Color.FromArgb(37, 99, 235), 255, 36);
        btnHangUi.Margin = new Padding(3, 6, 3, 10);
        btnHangUi.Click += (_, _) => LaunchChildTool("--tool hangsim --seconds 14");

        var btnDeadlockUi = DarkTheme.CreateButton("Open Win32 Mutex DeadlockSim", DarkTheme.CoralRed, 255, 36);
        btnDeadlockUi.Margin = new Padding(3, 0, 3, 12);
        btnDeadlockUi.Click += (_, _) => LaunchChildTool("--tool deadlocksim --seconds 22");

        var btnStopAll = DarkTheme.CreateButton("Stop All Simulators & Restore", Color.FromArgb(71, 85, 105), 255, 36);
        btnStopAll.Click += (_, _) =>
        {
            StopAllLaunchedSimulators();
            _host.RestoreAllNow("Test Lab Stop All & Restore");
            AppendLabLog("Stopped all active simulator processes and restored all journaled settings.");
        };

        hangFlow.Controls.AddRange([btnHangUi, btnDeadlockUi, btnStopAll]);
        hangSimBody.Controls.Add(hangFlow);

        // Card C: Benchmark & LatencyProbe
        var benchCard = CreateSectionCard("EMPIRICAL BENCHMARK (5 OFF vs. 5 ON)", out var benchBody);
        var benchFlow = new FlowLayoutPanel { Dock = DockStyle.Fill, FlowDirection = FlowDirection.TopDown, WrapContents = false };

        var lblBenchDesc = new Label
        {
            Text = "Runs 5 controlled CPU-contention runs with FreezeGuard OFF and 5 runs ON, logging raw LatencyProbe CSVs and computing honest p50/p99 delay + guardian CPU% & RAM.",
            Size = new Size(275, 76),
            ForeColor = DarkTheme.TextSecondary,
            Font = DarkTheme.FontSmall
        };

        var btnQuickProbe = DarkTheme.CreateButton("Run 5s CSV LatencyProbe", Color.FromArgb(51, 65, 85), 255, 34);
        btnQuickProbe.Margin = new Padding(3, 6, 3, 10);
        btnQuickProbe.Click += async (_, _) =>
        {
            string csv = Path.Combine(_host.Paths.BaseDirectory, "benchmarks", $"probe_{DateTime.Now:HHmmss}.csv");
            AppendLabLog($"Running 5s LatencyProbe -> {csv} ...");
            var res = await Task.Run(() => LatencyProbeTool.RunAndLogToCsv(csv, durationSeconds: 5, targetSleepMs: 15));
            AppendLabLog($"LatencyProbe complete ({res.SampleCount} samples): Median={res.MedianOvershootMs:F3} ms | p95={res.P95OvershootMs:F3} ms | p99={res.P99OvershootMs:F3} ms | Max={res.MaxOvershootMs:F3} ms");
        };

        _btnRunBenchmark = DarkTheme.CreateButton("Run Full 5x5 Benchmark Suite", DarkTheme.Emerald, 255, 38);
        _btnRunBenchmark.Click += async (_, _) => await RunInteractiveBenchmarkAsync();

        benchFlow.Controls.AddRange([lblBenchDesc, btnQuickProbe, _btnRunBenchmark]);
        benchBody.Controls.Add(benchFlow);

        simGrid.Controls.Add(loadCard, 0, 0);
        simGrid.Controls.Add(hangSimCard, 1, 0);
        simGrid.Controls.Add(benchCard, 2, 0);

        // Bottom: Benchmark & Test Lab Console Output
        var outCard = CreateSectionCard("TEST LAB & BENCHMARK OUTPUT", out var outBody);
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
            Text = "FreezeGuard Test Lab Ready.\r\nUse the buttons above to launch safe load/hang simulators or run the 5-OFF / 5-ON responsiveness benchmark.\r\n"
        };
        outBody.Controls.Add(_txtLabConsole);

        split.Controls.Add(simGrid, 0, 0);
        split.Controls.Add(outCard, 0, 1);
        page.Controls.Add(split);
        return page;
    }

    private void SelectPage(int index)
    {
        _activePageIndex = index;
        for (int i = 0; i < _pages.Length; i++)
        {
            _pages[i].Visible = i == index;
            _navButtons[i].BackColor = i == index ? DarkTheme.BgCardElevated : DarkTheme.BgSidebar;
            _navButtons[i].ForeColor = i == index ? Color.White : DarkTheme.TextSecondary;
        }

        if (index == 1) PopulateRescueCandidates();
        if (index == 2) { RefreshRunningAppsDropdown(); RefreshProfilesGrid(); SyncControlsFromConfig(); }
        if (index == 3) RefreshHistoryGrid();
    }

    private void OnHostStateUpdated(EngineTickState state)
    {
        // Zero UI CPU overhead when closed/minimized to tray!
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
            if (_activePageIndex == 3 && Visible)
                RefreshHistoryGrid();
        });
    }

    private void RenderTickState(EngineTickState state)
    {
        var snap = state.Snapshot;
        var cfg = state.Config;
        var thresholds = cfg.GetEffectiveThresholds();
        bool hasHangOrRescue = state.ActiveHangs.Count > 0 || state.SuspendedCount > 0;
        var accent = DarkTheme.GetStateAccent(snap.EngineState, cfg.DryRun, hasHangOrRescue);

        string stateLabel = snap.EngineState switch
        {
            GuardEngineState.Paused => "⏸ PAUSED",
            GuardEngineState.Alerted => cfg.DryRun
                ? $"◈ DRY-RUN ALERT • {snap.CurrentPollIntervalMs}ms"
                : $"▲ ALERTED • {snap.CurrentPollIntervalMs}ms",
            _ => cfg.DryRun
                ? $"◈ DRY-RUN CALM • {snap.CurrentPollIntervalMs}ms"
                : $"● CALM • {snap.CurrentPollIntervalMs}ms"
        };

        _lblStatePill.Text = stateLabel;
        _lblStatePill.ForeColor = accent;
        _lblStatePill.BackColor = Color.FromArgb(28, accent);

        int activeCount = state.ActiveJournalEntries.Count;
        _btnRestoreAll.Text = $"Restore All ({activeCount})";
        _btnRestoreAll.BackColor = activeCount > 0 ? DarkTheme.Indigo : Color.FromArgb(51, 65, 85);

        // Dynamic Banners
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

        // Update Live Monitor cards & table when tab 0 is visible
        if (_activePageIndex == 0)
        {
            _cardCpu.ThresholdLineValue = thresholds.CpuAlertPercent;
            _cardCpu.PushSample(
                snap.TotalCpuPercent,
                $"{snap.TotalCpuPercent:F1}%",
                $"Alert > {thresholds.CpuAlertPercent:F0}% (for {thresholds.SustainedAlertSeconds:F1}s)",
                snap.TotalCpuPercent > thresholds.CpuAlertPercent ? DarkTheme.Amber : DarkTheme.Emerald);

            _cardRam.ThresholdLineValue = thresholds.MinAvailableRamPercent;
            _cardRam.PushSample(
                snap.AvailableRamPercent,
                $"{snap.AvailableRamPercent:F1}%  ({snap.AvailableRamGb:F1} GB)",
                $"Alert < {thresholds.MinAvailableRamPercent:F0}% of {snap.TotalRamGb:F1} GB",
                snap.AvailableRamPercent < thresholds.MinAvailableRamPercent ? DarkTheme.CoralRed : DarkTheme.SkyCyan);

            _cardOvershoot.ThresholdLineValue = thresholds.MaxOvershootMs;
            _cardOvershoot.PushSample(
                snap.SchedulerOvershootMs,
                $"{snap.SchedulerOvershootMs:F1} ms",
                $"50ms probe alert > {thresholds.MaxOvershootMs:F0} ms",
                snap.SchedulerOvershootMs > thresholds.MaxOvershootMs ? DarkTheme.CoralRed : DarkTheme.Emerald);

            _cardMitigations.PushSample(
                activeCount,
                $"{activeCount} active",
                $"Foreground: {Truncate(snap.ForegroundAppName, 24)} ({snap.ForegroundCpuPercent:F1}%)",
                activeCount > 0 ? DarkTheme.Amber : DarkTheme.Indigo);

            UpdateProcessesGrid(snap.Processes);
        }

        // Update Hang Doctor table if hangs changed or tab 1 is active
        if (_activePageIndex == 1 || state.ActiveHangs.Count != _latestHangs.Count)
        {
            _latestHangs = state.ActiveHangs;
            if (_activePageIndex == 1)
                UpdateHangDoctorView();
        }
    }

    private void UpdateProcessesGrid(IReadOnlyList<ProcessSample> processes)
    {
        int selectedPid = _gridProcesses.SelectedRows.Count > 0 &&
                          int.TryParse(_gridProcesses.SelectedRows[0].Cells[0].Value?.ToString(), out int sp)
            ? sp
            : -1;

        var top = processes.Take(35).ToList();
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
                row.Tag = string.IsNullOrEmpty(p.ToolTag) ? p.Identity.Name : p.ToolTag;
                row.Cells[0].Value = p.Identity.Pid;
                row.Cells[1].Value = p.DisplayName;
                row.Cells[2].Value = FormatRoleBadge(p);
                row.Cells[3].Value = $"{p.CpuPercent:F1}%";
                row.Cells[4].Value = $"{p.WorkingSetMb:F1}";

                row.Cells[2].Style.ForeColor = p.RoleState switch
                {
                    ProcessRoleState.SuspendedRescue => DarkTheme.CoralRed,
                    ProcessRoleState.ThrottledStage1 or ProcessRoleState.ThrottledStage2 or ProcessRoleState.ThrottledStage3 => DarkTheme.Amber,
                    ProcessRoleState.ForegroundBoosted => DarkTheme.SkyCyan,
                    ProcessRoleState.Foreground => DarkTheme.Emerald,
                    ProcessRoleState.Protected or ProcessRoleState.Ignored => DarkTheme.TextMuted,
                    _ => DarkTheme.TextSecondary
                };

                if (p.Identity.Pid == selectedPid)
                    row.Selected = true;
            }
        }
        finally
        {
            _gridProcesses.ResumeLayout();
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

        _lblHangBadge.Text = $"[{diag.CategoryLabel.ToUpperInvariant()}]  {diag.WindowTitle} (PID {diag.Pid}, UI Thread {diag.UiThreadId})";
        _lblHangBadge.ForeColor = diag.Category == HangCategory.PossibleDeadlock ? DarkTheme.CoralRed : DarkTheme.Amber;

        var lines = new List<string>
        {
            $"Detected (Local): {diag.DetectedAtUtc.ToLocalTime():yyyy-MM-dd HH:mm:ss}",
            $"Window Handle:    0x{diag.WindowHandle:X}  |  Process: {diag.ProcessName} (PID {diag.Pid})",
            $"Diagnosis Label:  {diag.CategoryLabel}",
            ""
        };
        lines.AddRange(diag.EvidenceLines);

        if (diag.WaitChainNodes.Count > 0)
        {
            lines.Add("");
            lines.Add("Detailed Wait Chain Traversal Nodes:");
            foreach (var n in diag.WaitChainNodes)
            {
                lines.Add($"  [{n.Index}] {n.ObjectType,-15} | {n.ObjectName,-38} | Status={n.WaitStatus,-9} | WaitMs={n.WaitTimeMs}");
            }
        }

        _txtHangEvidence.Text = string.Join(Environment.NewLine, lines);
    }

    private void PopulateRescueCandidates()
    {
        _chkRescueCandidates.Items.Clear();
        _rescueCandidateBacking.Clear();

        var snap = _host.LatestState?.Snapshot;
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
            "• Changes are written to journal.json first and automatically resume after the timer expires (or immediately if FreezeGuard exits).",
            "Confirm FreezeGuard Rescue",
            MessageBoxButtons.YesNo,
            MessageBoxIcon.Warning);

        if (confirm == DialogResult.Yes)
        {
            _host.ExecuteUserRescue(selected, hangCtx, secs);
            PopulateRescueCandidates();
        }
    }

    private void RefreshRunningAppsDropdown()
    {
        var snap = _host.LatestState?.Snapshot;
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
        {
            _gridProfiles.Rows.Add(kv.Key, kv.Value.ToString());
        }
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

        var filtered = query.TakeLast(250).Reverse().ToList();

        int throttles = all.Count(r => r.Kind is ActionKind.ThrottleStage1 or ActionKind.ThrottleStage2 or ActionKind.ThrottleStage3);
        int hangs = all.Count(r => r.Kind == ActionKind.HangDetected);
        int rescues = all.Count(r => r.Kind == ActionKind.RescueSuspend);
        int recoveries = all.Count(r => r.Kind == ActionKind.WatchdogRecovery);
        _lblHistoryStats.Text = $"Total Events: {all.Count}   |   Throttles: {throttles}   |   Hangs Diagnosed: {hangs}   |   Rescues: {rescues}   |   Watchdog Recoveries: {recoveries}";

        _gridHistory.SuspendLayout();
        try
        {
            _gridHistory.Rows.Clear();
            foreach (var r in filtered)
            {
                _gridHistory.Rows.Add(
                    r.TimestampUtc.ToLocalTime().ToString("HH:mm:ss"),
                    r.Kind.ToString(),
                    r.IsDryRun ? "Dry-Run" : "Live",
                    r.Pid > 0 ? $"{r.ProcessName} ({r.Pid})" : r.ProcessName,
                    r.Summary,
                    r.Reason);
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

    private async Task RunInteractiveBenchmarkAsync()
    {
        string exe = Environment.ProcessPath ?? string.Empty;
        if (!File.Exists(exe)) return;

        _btnRunBenchmark.Enabled = false;
        bool wasPaused = _host.IsPaused;
        _host.SetPaused(true); // Pause live UI guardian so BenchmarkRunner owns isolated OFF vs ON runs cleanly
        _host.RestoreAllNow("Preparing clean baseline for 5x5 Benchmark");

        try
        {
            AppendLabLog("================================================================");
            var report = await Task.Run(() => BenchmarkRunner.ExecuteSuite(
                exe,
                _host.Paths,
                runsPerMode: 5,
                runDurationSeconds: 10,
                msg => BeginInvokeSafe(() => AppendLabLog(msg))));

            AppendLabLog("----------------------------------------------------------------");
            AppendLabLog($"OFF (5 runs): Median={report.OffMedianOfMediansMs:F3} ms | p99={report.OffMedianP99Ms:F3} ms");
            AppendLabLog($"ON  (5 runs): Median={report.OnMedianOfMediansMs:F3} ms | p99={report.OnMedianP99Ms:F3} ms");
            AppendLabLog($"Guardian Overhead: CPU={report.AvgGuardianCpuPercent:F2}% | RAM={report.AvgGuardianRamMb:F1} MB");
            AppendLabLog($"Conclusion: {report.HonestConclusion}");
            AppendLabLog($"Full Report: {report.MarkdownReportPath}");
        }
        finally
        {
            _host.SetPaused(wasPaused);
            _btnRunBenchmark.Enabled = true;
        }
    }

    private void AppendLabLog(string line)
    {
        _txtLabConsole.AppendText($"[{DateTime.Now:HH:mm:ss}] {line}{Environment.NewLine}");
    }

    private void LoadInitialHistoryIntoFeed()
    {
        foreach (var rec in _host.History.GetAll().TakeLast(40))
            PrependLiveActionRow(rec);
    }

    private void PrependLiveActionRow(ActionRecord record)
    {
        var item = new ListViewItem(record.TimestampUtc.ToLocalTime().ToString("HH:mm:ss"));
        item.SubItems.Add(record.Summary);
        item.SubItems.Add(record.Reason);
        item.ForeColor = record.IsDryRun
            ? DarkTheme.SkyCyan
            : record.Kind switch
            {
                ActionKind.HangDetected or ActionKind.RescueSuspend => DarkTheme.CoralRed,
                ActionKind.ThrottleStage1 or ActionKind.ThrottleStage2 or ActionKind.ThrottleStage3 => DarkTheme.Amber,
                ActionKind.RestoreAll or ActionKind.RestoreProcess or ActionKind.WatchdogRecovery => DarkTheme.Emerald,
                _ => DarkTheme.TextPrimary
            };

        _listLiveActions.Items.Insert(0, item);
        while (_listLiveActions.Items.Count > 120)
            _listLiveActions.Items.RemoveAt(_listLiveActions.Items.Count - 1);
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
        ProcessRoleState.SuspendedRescue => "SUSPENDED (Rescue)",
        ProcessRoleState.ThrottledStage3 => "Stage 3 (1 Core Free)",
        ProcessRoleState.ThrottledStage2 => "Stage 2 (Low MemPrio)",
        ProcessRoleState.ThrottledStage1 => "Stage 1 (EcoQoS)",
        ProcessRoleState.HeadroomLimited => "Headroom (1 Core Free)",
        ProcessRoleState.ForegroundBoosted => "Foreground [Boosted]",
        ProcessRoleState.Foreground => "Foreground",
        ProcessRoleState.Ignored => "Ignored (Profile)",
        ProcessRoleState.Protected => "Protected",
        _ => p.Profile != AppProfileMode.Normal ? $"Normal [{p.Profile}]" : "Normal"
    };

    private static Panel CreateSectionCard(string title, out Panel bodyPanel)
    {
        var outer = new Panel
        {
            Dock = DockStyle.Fill,
            Margin = new Padding(6),
            Padding = new Padding(12, 10, 12, 12),
            BackColor = DarkTheme.BgCard
        };
        outer.Paint += (_, e) =>
        {
            using var pen = new Pen(DarkTheme.BorderSubtle, 1f);
            e.Graphics.DrawRectangle(pen, 0, 0, outer.Width - 1, outer.Height - 1);
        };

        var lbl = new Label
        {
            Dock = DockStyle.Top,
            Height = 24,
            Text = title,
            Font = DarkTheme.FontSmall,
            ForeColor = DarkTheme.TextSecondary
        };

        bodyPanel = new Panel
        {
            Dock = DockStyle.Fill,
            BackColor = DarkTheme.BgCard,
            Padding = new Padding(0, 4, 0, 0)
        };

        outer.Controls.Add(bodyPanel);
        outer.Controls.Add(lbl);
        return outer;
    }

    private static CheckBox CreateHeaderCheck(string text) => new()
    {
        Text = text,
        AutoSize = true,
        ForeColor = DarkTheme.TextPrimary,
        Font = DarkTheme.FontBody,
        Margin = new Padding(8, 7, 6, 0),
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
        table.RowStyles.Add(new RowStyle(SizeType.Absolute, 38f));
        table.Controls.Add(new Label
        {
            Text = label,
            ForeColor = DarkTheme.TextPrimary,
            AutoSize = true,
            Margin = new Padding(3, 8, 3, 3)
        }, 0, row);
        control.Margin = new Padding(3, 5, 3, 3);
        table.Controls.Add(control, 1, row);
    }

    private static decimal ClampDec(double v, NumericUpDown num)
        => Math.Clamp((decimal)v, num.Minimum, num.Maximum);

    private static string Truncate(string s, int max)
        => s.Length <= max ? s : s[..(max - 1)] + "…";
}
