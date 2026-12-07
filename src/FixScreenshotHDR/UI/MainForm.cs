using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using FixScreenshotHDR.Capture;
using FixScreenshotHDR.Config;
using FixScreenshotHDR.Integration;
using Microsoft.Win32;
using ColorMode = FixScreenshotHDR.Config.ColorMode;

namespace FixScreenshotHDR.UI;

public sealed class MainForm : Form
{
    private const int DWMWA_WINDOW_CORNER_PREFERENCE = 33;
    private const int DWMWA_BORDER_COLOR = 34;
    private const int DWMWCP_ROUND = 2;
    private const int WM_NCLBUTTONDOWN = 0x00A1;
    private const int HTCAPTION = 0x02;

    private readonly NavRailControl _navRail;
    private readonly Panel _contentHost;
    private readonly Panel _chromeBarPanel;
    private readonly Panel _tabPagesHost;
    private readonly Panel _overviewPanel;
    private readonly Panel _displaysPanel;
    private readonly Panel _settingsPanel;

    private readonly ChromeActionButton _minimizeBtn;
    private readonly ChromeActionButton _closeBtn;

    // Overview — Center Column
    private readonly MetricAccentCard _kpiDisplaysCard;
    private readonly MetricAccentCard _kpiScaleCard;
    private readonly MetricAccentCard _kpiToneCard;
    private readonly HeroPowerCard _heroCard;
    private readonly GradientSegmentControl _overviewToneSegment;
    private readonly Label _overviewToneDescLabel;
    private readonly QuickChipToggle _chipWinShiftS;
    private readonly QuickChipToggle _chipPrintScreen;
    private readonly QuickChipToggle _chipToast;

    // Overview — Right Column
    private readonly SoftCardPanel _miniDisplaysCard;
    private readonly Panel _miniDisplaysList;
    private readonly Panel _historyListPanel;
    private readonly GradientToggleSwitch _overviewStartupToggle;

    // Displays Tab
    private readonly Panel _displaysCardsHost;

    // Settings Tab
    private readonly GradientToggleSwitch _setWinShiftSToggle;
    private readonly GradientToggleSwitch _setPrintScreenToggle;
    private readonly GradientToggleSwitch _setCtrlShiftSToggle;
    private readonly GradientSegmentControl _settingsToneSegment;
    private readonly GradientToggleSwitch _setStartupToggle;
    private readonly GradientToggleSwitch _setAutoSaveToggle;
    private readonly GradientToggleSwitch _setToastToggle;
    private readonly GradientToggleSwitch _setAutoOpenToggle;

    private AppSettings _currentSettings = new();
    private bool _runAtStartup;
    private string? _lastSavedPath;
    private bool _suppressEvents;
    private bool _allowClose;
    private readonly Icon? _appIcon;

    public event Action<bool>? MasterEnabledToggled;
    public event Action? SnipRequested;
    public event Action? EditLastRequested;
    public event Action? OpenScreenshotsFolderRequested;
    public event Action? QuitRequested;
    public event Action<AppSettings, bool>? SettingsUpdated;

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int attrValue, int attrSize);

    [DllImport("user32.dll")]
    private static extern bool ReleaseCapture();

    [DllImport("user32.dll")]
    private static extern IntPtr SendMessage(IntPtr hWnd, int msg, IntPtr wParam, IntPtr lParam);

    private sealed class ChromeActionButton : Control
    {
        private readonly bool _isClose;
        private bool _hovered;

        public ChromeActionButton(bool isClose)
        {
            _isClose = isClose;
            SetStyle(
                ControlStyles.AllPaintingInWmPaint |
                ControlStyles.UserPaint |
                ControlStyles.OptimizedDoubleBuffer |
                ControlStyles.ResizeRedraw,
                true);
            DoubleBuffered = true;
            Cursor = Cursors.Hand;
            Size = new Size(26, 26);
        }

        protected override void OnMouseEnter(EventArgs e) { _hovered = true; Invalidate(); base.OnMouseEnter(e); }
        protected override void OnMouseLeave(EventArgs e) { _hovered = false; Invalidate(); base.OnMouseLeave(e); }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.Clear(Parent?.BackColor ?? ThemePalette.CanvasBg);

            if (_hovered)
            {
                Color bg = _isClose ? ThemePalette.DangerBg : ThemePalette.CardBg;
                using var fill = new SolidBrush(bg);
                g.FillEllipse(fill, 1, 1, Width - 3, Height - 3);
            }

            Color fg = _hovered && _isClose
                ? ThemePalette.DangerSoft
                : (_hovered ? ThemePalette.TextPrimary : ThemePalette.TextSecondary);

            float cx = Width / 2f;
            float cy = Height / 2f;
            float r = Math.Max(3.5f, Width * 0.17f);
            using var pen = new Pen(fg, 1.5f) { StartCap = LineCap.Round, EndCap = LineCap.Round };

            if (_isClose)
            {
                g.DrawLine(pen, cx - r, cy - r, cx + r, cy + r);
                g.DrawLine(pen, cx + r, cy - r, cx - r, cy + r);
            }
            else
            {
                g.DrawLine(pen, cx - r, cy, cx + r, cy);
            }
        }
    }

    public MainForm()
    {
        SuspendLayout();

        Text = "FixScreenshotHDR";
        AutoScaleDimensions = new SizeF(96f, 96f);
        AutoScaleMode = AutoScaleMode.Dpi;
        Font = ThemePalette.ResolveFont("Segoe UI Variable Text", 9.0f);
        FormBorderStyle = FormBorderStyle.None;
        MaximizeBox = false;
        MinimizeBox = true;
        StartPosition = FormStartPosition.CenterScreen;
        BackColor = ThemePalette.CanvasBg;
        ForeColor = ThemePalette.TextPrimary;
        ClientSize = new Size(840, 540);
        DoubleBuffered = true;

        _appIcon = !string.IsNullOrWhiteSpace(Environment.ProcessPath) && File.Exists(Environment.ProcessPath)
            ? Icon.ExtractAssociatedIcon(Environment.ProcessPath)
            : null;
        if (_appIcon is not null)
        {
            Icon = _appIcon;
        }

        // 1. Left Navigation Rail (64px)
        _navRail = new NavRailControl
        {
            Dock = DockStyle.Left,
            Width = 64
        };
        _navRail.TabSelected += tab => SelectTab((int)tab);
        _navRail.QuitRequested += () => QuitRequested?.Invoke();

        // 2. Main Content Host (776 x 540)
        _contentHost = new Panel
        {
            Dock = DockStyle.Fill,
            BackColor = ThemePalette.CanvasBg
        };

        _chromeBarPanel = new Panel
        {
            Dock = DockStyle.Top,
            Height = 34,
            BackColor = ThemePalette.CanvasBg
        };
        AttachDragHandler(_chromeBarPanel);

        _minimizeBtn = new ChromeActionButton(isClose: false)
        {
            Location = new Point(708, 8),
            Size = new Size(26, 26)
        };
        _minimizeBtn.Click += (_, _) => WindowState = FormWindowState.Minimized;

        _closeBtn = new ChromeActionButton(isClose: true)
        {
            Location = new Point(738, 8),
            Size = new Size(26, 26)
        };
        _closeBtn.Click += (_, _) => Hide();

        _chromeBarPanel.Controls.Add(_minimizeBtn);
        _chromeBarPanel.Controls.Add(_closeBtn);

        _tabPagesHost = new Panel
        {
            Dock = DockStyle.Fill,
            BackColor = ThemePalette.CanvasBg
        };

        _overviewPanel = new Panel { Dock = DockStyle.Fill, BackColor = ThemePalette.CanvasBg };
        _displaysPanel = new Panel { Dock = DockStyle.Fill, BackColor = ThemePalette.CanvasBg, Visible = false };
        _settingsPanel = new Panel { Dock = DockStyle.Fill, BackColor = ThemePalette.CanvasBg, Visible = false };
        AttachDragHandler(_overviewPanel);
        AttachDragHandler(_displaysPanel);
        AttachDragHandler(_settingsPanel);

        // ======================== OVERVIEW TAB ========================
        var ovTitle = MakeTitleLabel("Overview", 24, 0);
        var ovSub = MakeMutedLabel("HDR-to-SDR screenshot engine", 25, 30, 320, 18);
        AttachDragHandler(ovTitle);
        AttachDragHandler(ovSub);
        _overviewPanel.Controls.Add(ovTitle);
        _overviewPanel.Controls.Add(ovSub);

        _kpiDisplaysCard = new MetricAccentCard
        {
            Location = new Point(24, 58),
            Size = new Size(136, 86),
            LabelText = "HDR Displays",
            ValueText = "—",
            SubText = "Live CCD",
            SubTextColor = ThemePalette.AccentGreenSoft,
            AccentTop = ThemePalette.AccentYellow,
            AccentBottom = ThemePalette.AccentGreen,
            Glyph = MetricGlyph.Monitors
        };

        _kpiScaleCard = new MetricAccentCard
        {
            Location = new Point(172, 58),
            Size = new Size(136, 86),
            LabelText = "White Scale",
            ValueText = "1.00×",
            SubText = "80 nits",
            SubTextColor = ThemePalette.TextSecondary,
            AccentTop = ThemePalette.AccentLime,
            AccentBottom = ThemePalette.AccentGreen,
            Glyph = MetricGlyph.Scale
        };

        _kpiToneCard = new MetricAccentCard
        {
            Location = new Point(320, 58),
            Size = new Size(136, 86),
            LabelText = "Tone Mode",
            ValueText = "SDR 1:1",
            SubText = "Click to toggle",
            SubTextColor = ThemePalette.AccentYellowSoft,
            AccentTop = ThemePalette.AccentYellow,
            AccentBottom = ThemePalette.AccentLime,
            Glyph = MetricGlyph.Tone,
            Clickable = true
        };
        _kpiToneCard.Click += (_, _) =>
        {
            var next = _currentSettings.ColorMode == ColorMode.SdrExact
                ? ColorMode.HdrHighlightRollOff
                : ColorMode.SdrExact;
            SetColorModeFromUi(next);
        };

        _overviewPanel.Controls.Add(_kpiDisplaysCard);
        _overviewPanel.Controls.Add(_kpiScaleCard);
        _overviewPanel.Controls.Add(_kpiToneCard);

        _heroCard = new HeroPowerCard
        {
            Location = new Point(24, 154),
            Size = new Size(432, 168)
        };
        _heroCard.PowerToggled += enabled =>
        {
            if (_suppressEvents) return;
            _currentSettings.IsEnabled = enabled;
            _navRail.FixActive = enabled;
            MasterEnabledToggled?.Invoke(enabled);
        };
        _heroCard.SnipClicked += () => SnipRequested?.Invoke();
        _heroCard.EditLastClicked += () => EditLastRequested?.Invoke();
        _overviewPanel.Controls.Add(_heroCard);

        var toneCard = new SoftCardPanel
        {
            Location = new Point(24, 332),
            Size = new Size(432, 156),
            CornerRadius = 14
        };

        var toneHeader = new Label
        {
            Text = "COLOR TONE MODE",
            UseMnemonic = false,
            Font = ThemePalette.ResolveFont("Segoe UI Variable Text", 7.75f, FontStyle.Bold),
            ForeColor = ThemePalette.TextSecondary,
            BackColor = ThemePalette.CardBg,
            Location = new Point(16, 13),
            Size = new Size(124, 16)
        };

        _overviewToneDescLabel = new Label
        {
            Text = "Exact 1:1 SDR colors & #FFFFFF",
            UseMnemonic = false,
            Font = ThemePalette.ResolveFont("Segoe UI Variable Text", 8.0f),
            ForeColor = ThemePalette.AccentGreenSoft,
            BackColor = ThemePalette.CardBg,
            Location = new Point(144, 12),
            Size = new Size(272, 18),
            TextAlign = ContentAlignment.MiddleRight
        };

        _overviewToneSegment = new GradientSegmentControl
        {
            Location = new Point(16, 36),
            Size = new Size(400, 36)
        };
        _overviewToneSegment.SelectedIndexChanged += (_, _) =>
        {
            if (_suppressEvents) return;
            SetColorModeFromUi(_overviewToneSegment.SelectedIndex == 0
                ? ColorMode.SdrExact
                : ColorMode.HdrHighlightRollOff);
        };

        var toneDiv = new Panel
        {
            Location = new Point(16, 82),
            Size = new Size(400, 1),
            BackColor = ThemePalette.Divider
        };

        _chipWinShiftS = new QuickChipToggle
        {
            Location = new Point(16, 94),
            Size = new Size(126, 48),
            ChipTitle = "Win+Shift+S"
        };
        _chipWinShiftS.CheckedChanged += (_, _) =>
        {
            if (_suppressEvents) return;
            _currentSettings.OverrideWinShiftS = _chipWinShiftS.Checked;
            SyncSettingsControlsAndEmit();
        };

        _chipPrintScreen = new QuickChipToggle
        {
            Location = new Point(153, 94),
            Size = new Size(126, 48),
            ChipTitle = "PrintScreen"
        };
        _chipPrintScreen.CheckedChanged += (_, _) =>
        {
            if (_suppressEvents) return;
            _currentSettings.OverridePrintScreen = _chipPrintScreen.Checked;
            SyncSettingsControlsAndEmit();
        };

        _chipToast = new QuickChipToggle
        {
            Location = new Point(290, 94),
            Size = new Size(126, 48),
            ChipTitle = "Win+N Toast"
        };
        _chipToast.CheckedChanged += (_, _) =>
        {
            if (_suppressEvents) return;
            _currentSettings.ShowCaptureToast = _chipToast.Checked;
            SyncSettingsControlsAndEmit();
        };

        toneCard.Controls.Add(toneHeader);
        toneCard.Controls.Add(_overviewToneDescLabel);
        toneCard.Controls.Add(_overviewToneSegment);
        toneCard.Controls.Add(toneDiv);
        toneCard.Controls.Add(_chipWinShiftS);
        toneCard.Controls.Add(_chipPrintScreen);
        toneCard.Controls.Add(_chipToast);
        _overviewPanel.Controls.Add(toneCard);

        // Center-Right Column Vertical Divider
        var colDivider = new Panel
        {
            Location = new Point(478, 4),
            Size = new Size(1, 484),
            BackColor = ThemePalette.Divider
        };
        _overviewPanel.Controls.Add(colDivider);

        // Right Column: Mini Displays Snapshot
        _miniDisplaysCard = new SoftCardPanel
        {
            Location = new Point(500, 18),
            Size = new Size(252, 112),
            ShowAccentBar = true,
            AccentTopColor = ThemePalette.AccentYellow,
            AccentBottomColor = ThemePalette.AccentGreen
        };

        var miniDispTitle = new Label
        {
            Text = "Monitors",
            Font = ThemePalette.ResolveFont("Segoe UI Variable Text", 9.0f, FontStyle.Bold),
            ForeColor = ThemePalette.TextPrimary,
            BackColor = ThemePalette.CardBg,
            Location = new Point(26, 12),
            Size = new Size(140, 20)
        };

        var miniDispLink = MakeActionLink("Details →", 174, 12, 62, () => SelectTab(1));
        miniDispLink.BackColor = ThemePalette.CardBg;

        _miniDisplaysList = new Panel
        {
            Location = new Point(26, 36),
            Size = new Size(210, 62),
            BackColor = ThemePalette.CardBg
        };

        _miniDisplaysCard.Controls.Add(miniDispTitle);
        _miniDisplaysCard.Controls.Add(miniDispLink);
        _miniDisplaysCard.Controls.Add(_miniDisplaysList);
        _overviewPanel.Controls.Add(_miniDisplaysCard);

        // Right Column: History / Recent Snips
        var historyTitle = new Label
        {
            Text = "History",
            Font = ThemePalette.ResolveFont("Segoe UI Variable Display Semib", 11.5f, FontStyle.Bold),
            ForeColor = ThemePalette.TextPrimary,
            BackColor = ThemePalette.CanvasBg,
            Location = new Point(500, 142),
            Size = new Size(120, 22)
        };

        var openFolderLink = MakeActionLink("Open Folder", 662, 144, 90, () => OpenScreenshotsFolderRequested?.Invoke());

        _historyListPanel = new Panel
        {
            Location = new Point(500, 172),
            Size = new Size(252, 198),
            BackColor = ThemePalette.CanvasBg
        };

        _overviewPanel.Controls.Add(historyTitle);
        _overviewPanel.Controls.Add(openFolderLink);
        _overviewPanel.Controls.Add(_historyListPanel);

        // Right Column Bottom: Silent Boot Row + Hide to Tray / Quit
        var bootCard = new SoftCardPanel
        {
            Location = new Point(500, 384),
            Size = new Size(252, 50),
            CornerRadius = 12
        };

        var bootLabel = new Label
        {
            Text = "Start with Windows",
            Font = ThemePalette.ResolveFont("Segoe UI Variable Text", 8.75f, FontStyle.Bold),
            ForeColor = ThemePalette.TextPrimary,
            BackColor = ThemePalette.CardBg,
            Location = new Point(14, 12),
            Size = new Size(164, 22),
            TextAlign = ContentAlignment.MiddleLeft
        };

        _overviewStartupToggle = new GradientToggleSwitch
        {
            Location = new Point(192, 11),
            Size = new Size(44, 24)
        };
        _overviewStartupToggle.CheckedChanged += (_, _) =>
        {
            if (_suppressEvents) return;
            _runAtStartup = _overviewStartupToggle.Checked;
            SyncSettingsControlsAndEmit();
        };

        bootCard.Controls.Add(bootLabel);
        bootCard.Controls.Add(_overviewStartupToggle);
        _overviewPanel.Controls.Add(bootCard);

        var hideBtn = new VioletPillButton
        {
            Text = "Hide to Tray",
            ButtonStyle = VioletButtonStyle.OutlinePill,
            Location = new Point(500, 446),
            Size = new Size(148, 38),
            CornerRadius = 11
        };
        hideBtn.Click += (_, _) => Hide();

        var quitBtn = new VioletPillButton
        {
            Text = "Quit",
            ButtonStyle = VioletButtonStyle.DangerOutline,
            Location = new Point(658, 446),
            Size = new Size(94, 38),
            CornerRadius = 11
        };
        quitBtn.Click += (_, _) => QuitRequested?.Invoke();

        _overviewPanel.Controls.Add(hideBtn);
        _overviewPanel.Controls.Add(quitBtn);

        // ======================== DISPLAYS TAB ========================
        var dispTitle = MakeTitleLabel("Connected Displays", 24, 0);
        var dispSub = MakeMutedLabel("Live per-monitor HDR & SDR white-level telemetry", 25, 30, 460, 18);
        AttachDragHandler(dispTitle);
        AttachDragHandler(dispSub);

        var refreshBtn = new VioletPillButton
        {
            Text = "Refresh",
            ButtonStyle = VioletButtonStyle.PrimaryViolet,
            Location = new Point(640, 12),
            Size = new Size(112, 34),
            CornerRadius = 10
        };
        refreshBtn.Click += (_, _) => PopulateDisplays();

        _displaysCardsHost = new Panel
        {
            Location = new Point(22, 64),
            Size = new Size(734, 428),
            BackColor = ThemePalette.CanvasBg,
            AutoScroll = true
        };

        _displaysPanel.Controls.Add(dispTitle);
        _displaysPanel.Controls.Add(dispSub);
        _displaysPanel.Controls.Add(refreshBtn);
        _displaysPanel.Controls.Add(_displaysCardsHost);

        // ======================== SETTINGS TAB ========================
        var setTitle = MakeTitleLabel("Settings", 24, 0);
        var setSub = MakeMutedLabel("Keyboard hooks, startup behavior, and capture workflow", 25, 30, 480, 18);
        AttachDragHandler(setTitle);
        AttachDragHandler(setSub);
        _settingsPanel.Controls.Add(setTitle);
        _settingsPanel.Controls.Add(setSub);

        var shortcutsCard = new SoftCardPanel
        {
            Location = new Point(24, 62),
            Size = new Size(354, 372),
            ShowAccentBar = true,
            AccentTopColor = ThemePalette.AccentYellow,
            AccentBottomColor = ThemePalette.AccentGreen
        };

        var scTitle = new Label
        {
            Text = "Keyboard Shortcuts",
            Font = ThemePalette.ResolveFont("Segoe UI Variable Display Semib", 11.0f, FontStyle.Bold),
            ForeColor = ThemePalette.TextPrimary,
            BackColor = ThemePalette.CardBg,
            Location = new Point(28, 16),
            Size = new Size(280, 22)
        };
        shortcutsCard.Controls.Add(scTitle);

        int sy = 54;
        _setWinShiftSToggle = AddSettingsSwitchRow(
            shortcutsCard,
            "Override Win + Shift + S",
            "Replaces default Snipping Tool overlay",
            ref sy,
            val =>
            {
                _currentSettings.OverrideWinShiftS = val;
                SyncSettingsControlsAndEmit();
            });

        _setPrintScreenToggle = AddSettingsSwitchRow(
            shortcutsCard,
            "Override Print Screen",
            "Captures HDR-corrected screenshot",
            ref sy,
            val =>
            {
                _currentSettings.OverridePrintScreen = val;
                SyncSettingsControlsAndEmit();
            });

        _setCtrlShiftSToggle = AddSettingsSwitchRow(
            shortcutsCard,
            "Backup Hotkey (Ctrl + Shift + S)",
            "Works even over admin windows",
            ref sy,
            val =>
            {
                _currentSettings.EnableBackupHotkeyCtrlShiftS = val;
                SyncSettingsControlsAndEmit();
            });

        var scToneHeader = new Label
        {
            Text = "COLOR TONE MODE",
            Font = ThemePalette.ResolveFont("Segoe UI Variable Text", 7.75f, FontStyle.Bold),
            ForeColor = ThemePalette.TextSecondary,
            BackColor = ThemePalette.CardBg,
            Location = new Point(28, 286),
            Size = new Size(200, 16)
        };

        _settingsToneSegment = new GradientSegmentControl
        {
            Location = new Point(28, 308),
            Size = new Size(302, 36)
        };
        _settingsToneSegment.SelectedIndexChanged += (_, _) =>
        {
            if (_suppressEvents) return;
            SetColorModeFromUi(_settingsToneSegment.SelectedIndex == 0
                ? ColorMode.SdrExact
                : ColorMode.HdrHighlightRollOff);
        };

        shortcutsCard.Controls.Add(scToneHeader);
        shortcutsCard.Controls.Add(_settingsToneSegment);
        _settingsPanel.Controls.Add(shortcutsCard);

        var workflowCard = new SoftCardPanel
        {
            Location = new Point(398, 62),
            Size = new Size(354, 372),
            ShowAccentBar = true,
            AccentTopColor = ThemePalette.AccentLime,
            AccentBottomColor = ThemePalette.AccentGreen
        };

        var wfTitle = new Label
        {
            Text = "Workflow & Startup",
            UseMnemonic = false,
            Font = ThemePalette.ResolveFont("Segoe UI Variable Display Semib", 11.0f, FontStyle.Bold),
            ForeColor = ThemePalette.TextPrimary,
            BackColor = ThemePalette.CardBg,
            Location = new Point(28, 16),
            Size = new Size(280, 22)
        };
        workflowCard.Controls.Add(wfTitle);

        int wy = 54;
        _setStartupToggle = AddSettingsSwitchRow(
            workflowCard,
            "Start with Windows",
            "Runs silently in system tray on boot",
            ref wy,
            val =>
            {
                _runAtStartup = val;
                SyncSettingsControlsAndEmit();
            });

        _setAutoSaveToggle = AddSettingsSwitchRow(
            workflowCard,
            "Auto-Save PNGs",
            "Saves captures to Pictures\\Screenshots",
            ref wy,
            val =>
            {
                _currentSettings.AutoSaveToScreenshotsFolder = val;
                SyncSettingsControlsAndEmit();
            });

        _setToastToggle = AddSettingsSwitchRow(
            workflowCard,
            "Windows Notification (Win + N)",
            "Click notification to open in editor",
            ref wy,
            val =>
            {
                _currentSettings.ShowCaptureToast = val;
                SyncSettingsControlsAndEmit();
            });

        _setAutoOpenToggle = AddSettingsSwitchRow(
            workflowCard,
            "Auto-Open Snipping Tool Editor",
            "Opens editor right after capturing",
            ref wy,
            val =>
            {
                _currentSettings.AutoOpenInSnippingTool = val;
                SyncSettingsControlsAndEmit();
            });

        var openDirBtn = new VioletPillButton
        {
            Text = "Open Screenshots Folder",
            ButtonStyle = VioletButtonStyle.OutlinePill,
            Location = new Point(28, 308),
            Size = new Size(302, 36),
            CornerRadius = 10
        };
        openDirBtn.Click += (_, _) => OpenScreenshotsFolderRequested?.Invoke();
        workflowCard.Controls.Add(openDirBtn);
        _settingsPanel.Controls.Add(workflowCard);

        var setFooterInfo = new Label
        {
            Text = "FixScreenshotHDR v1.2.4  •  DXGI FP16 Per-Monitor Engine",
            Font = ThemePalette.ResolveFont("Segoe UI Variable Text", 8.25f),
            ForeColor = ThemePalette.TextMuted,
            BackColor = ThemePalette.CanvasBg,
            Location = new Point(24, 456),
            Size = new Size(440, 20)
        };

        var setHideBtn = new VioletPillButton
        {
            Text = "Hide to Tray",
            ButtonStyle = VioletButtonStyle.OutlinePill,
            Location = new Point(536, 448),
            Size = new Size(112, 36),
            CornerRadius = 10
        };
        setHideBtn.Click += (_, _) => Hide();

        var setQuitBtn = new VioletPillButton
        {
            Text = "Quit App",
            ButtonStyle = VioletButtonStyle.DangerOutline,
            Location = new Point(658, 448),
            Size = new Size(94, 36),
            CornerRadius = 10
        };
        setQuitBtn.Click += (_, _) => QuitRequested?.Invoke();

        _settingsPanel.Controls.Add(setFooterInfo);
        _settingsPanel.Controls.Add(setHideBtn);
        _settingsPanel.Controls.Add(setQuitBtn);

        _tabPagesHost.Controls.Add(_overviewPanel);
        _tabPagesHost.Controls.Add(_displaysPanel);
        _tabPagesHost.Controls.Add(_settingsPanel);

        // Add Fill host first, then Top chrome bar so Dock ordering places chrome bar at y=0..34!
        _contentHost.Controls.Add(_tabPagesHost);
        _contentHost.Controls.Add(_chromeBarPanel);

        Controls.Add(_contentHost);
        Controls.Add(_navRail);

        ResumeLayout(false);
        PerformLayout();

        SystemEvents.DisplaySettingsChanged += OnDisplaySettingsChanged;
        PopulateDisplays();
        RefreshHistory();
    }

    public string StatusText => _heroCard.StatusText;
    public int SelectedTabIndex => (int)_navRail.SelectedTab;

    protected override CreateParams CreateParams
    {
        get
        {
            const int CS_DROPSHADOW = 0x00020000;
            CreateParams cp = base.CreateParams;
            cp.ClassStyle |= CS_DROPSHADOW;
            return cp;
        }
    }

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        ApplyWindowFrameAttributes();
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        base.OnPaint(e);
        using var borderPen = new Pen(ThemePalette.Divider, 1f);
        e.Graphics.DrawRectangle(borderPen, 0, 0, Width - 1, Height - 1);
    }

    protected override void OnFormClosing(FormClosingEventArgs e)
    {
        if (e.CloseReason == CloseReason.UserClosing && !_allowClose)
        {
            e.Cancel = true;
            Hide();
            return;
        }

        base.OnFormClosing(e);
    }

    public void ForceClose()
    {
        _allowClose = true;
        Close();
    }

    public void SelectTab(int index)
    {
        int clamped = Math.Clamp(index, 0, 2);
        _navRail.SelectedTab = (NavTab)clamped;
        _overviewPanel.Visible = clamped == 0;
        _displaysPanel.Visible = clamped == 1;
        _settingsPanel.Visible = clamped == 2;
    }

    public void RefreshFromState(AppSettings settings, bool runAtStartup, string? lastSavedPath)
    {
        _suppressEvents = true;
        try
        {
            _currentSettings = new AppSettings
            {
                ColorMode = settings.ColorMode,
                IsEnabled = settings.IsEnabled,
                OverrideWinShiftS = settings.OverrideWinShiftS,
                OverridePrintScreen = settings.OverridePrintScreen,
                EnableBackupHotkeyCtrlShiftS = settings.EnableBackupHotkeyCtrlShiftS,
                AutoSaveToScreenshotsFolder = settings.AutoSaveToScreenshotsFolder,
                ShowCaptureToast = settings.ShowCaptureToast,
                AutoOpenInSnippingTool = settings.AutoOpenInSnippingTool,
                FirstRunNotificationShown = settings.FirstRunNotificationShown
            };
            _runAtStartup = runAtStartup;
            _lastSavedPath = lastSavedPath;

            SyncAllControlsVisual();
            RefreshHistory();
        }
        finally
        {
            _suppressEvents = false;
        }
    }

    public void PopulateDisplays()
    {
        List<CapturedMonitorInfo> monitors;
        try
        {
            monitors = DxgiScreenCapturer.ProbeMonitors();
        }
        catch
        {
            monitors = new List<CapturedMonitorInfo>();
        }

        UpdateDisplayKpis(monitors);
        PopulateMiniDisplays(monitors);
        PopulateFullDisplayMeters(monitors);
    }

    public void RefreshHistory()
    {
        _historyListPanel.SuspendLayout();
        while (_historyListPanel.Controls.Count > 0)
        {
            Control c = _historyListPanel.Controls[0];
            _historyListPanel.Controls.RemoveAt(0);
            c.Dispose();
        }

        var candidates = CollectRecentScreenshotFiles(3);
        int rowW = _historyListPanel.Width;

        if (candidates.Count == 0)
        {
            var emptyCard = new SoftCardPanel
            {
                Location = new Point(0, 0),
                Size = new Size(rowW, S(78)),
                CornerRadius = 12
            };
            var emptyLbl = new Label
            {
                Text = "No recent captures yet.\nPress Win+Shift+S to take a snip.",
                Font = ThemePalette.ResolveFont("Segoe UI Variable Text", 8.25f),
                ForeColor = ThemePalette.TextSecondary,
                BackColor = ThemePalette.CardBg,
                Location = new Point(S(14), S(12)),
                Size = new Size(rowW - S(28), S(54)),
                TextAlign = ContentAlignment.MiddleLeft
            };
            emptyCard.Controls.Add(emptyLbl);
            _historyListPanel.Controls.Add(emptyCard);
        }
        else
        {
            int y = 0;
            int rowH = S(52);
            int gap = S(8);
            foreach (FileInfo fi in candidates)
            {
                (Bitmap? thumb, string dims) = LoadThumbAndDimensions(fi.FullName);
                string title = FormatRelativeTimestamp(fi.LastWriteTime);
                string sub = string.IsNullOrEmpty(dims) ? fi.Name : dims;

                var row = new RecentCaptureRow(fi.FullName, title, sub, thumb)
                {
                    Location = new Point(0, y),
                    Size = new Size(rowW, rowH)
                };
                bool isTemp = fi.DirectoryName is not null &&
                              fi.DirectoryName.StartsWith(AppSettings.SettingsDirectory, StringComparison.OrdinalIgnoreCase);
                row.EditClicked += path => SnippingToolLauncher.OpenInEditor(path, isTemp);
                _historyListPanel.Controls.Add(row);
                y += rowH + gap;
            }
        }

        _historyListPanel.ResumeLayout(true);
    }

    private void UpdateDisplayKpis(List<CapturedMonitorInfo> monitors)
    {
        int hdrCount = monitors.Count(m => m.AdvancedColorEnabled);
        _kpiDisplaysCard.ValueText = monitors.Count == 0
            ? "None"
            : (hdrCount > 0 ? $"{hdrCount} HDR" : $"{monitors.Count} SDR");
        _kpiDisplaysCard.SubText = monitors.Count > 0 ? $"{monitors.Count} connected" : "No outputs";

        if (hdrCount > 0)
        {
            var hdrMons = monitors.Where(m => m.AdvancedColorEnabled).ToList();
            float minScale = hdrMons.Min(m => m.WhiteScale);
            float maxScale = hdrMons.Max(m => m.WhiteScale);
            float minNits = hdrMons.Min(m => m.SdrWhiteNits);
            float maxNits = hdrMons.Max(m => m.SdrWhiteNits);

            _kpiScaleCard.ValueText = Math.Abs(maxScale - minScale) < 0.01f
                ? $"{minScale:F2}×"
                : $"{minScale:F2}–{maxScale:F2}×";
            _kpiScaleCard.SubText = Math.Abs(maxNits - minNits) < 1f
                ? $"{minNits:F0} nits"
                : $"{minNits:F0}–{maxNits:F0} nits";
        }
        else
        {
            _kpiScaleCard.ValueText = "1.00×";
            _kpiScaleCard.SubText = "80 nits (SDR)";
        }
    }

    private void PopulateMiniDisplays(List<CapturedMonitorInfo> monitors)
    {
        _miniDisplaysList.SuspendLayout();
        while (_miniDisplaysList.Controls.Count > 0)
        {
            Control c = _miniDisplaysList.Controls[0];
            _miniDisplaysList.Controls.RemoveAt(0);
            c.Dispose();
        }

        int w = _miniDisplaysList.Width;
        if (monitors.Count == 0)
        {
            var lbl = new Label
            {
                Text = "No active monitors found",
                Font = ThemePalette.ResolveFont("Segoe UI Variable Text", 8.25f),
                ForeColor = ThemePalette.TextSecondary,
                BackColor = ThemePalette.CardBg,
                Location = new Point(0, 0),
                Size = new Size(w, S(24))
            };
            _miniDisplaysList.Controls.Add(lbl);
        }
        else
        {
            int maxShow = Math.Min(2, monitors.Count);
            int rowH = S(26);
            for (int i = 0; i < maxShow; i++)
            {
                CapturedMonitorInfo m = monitors[i];
                var leftLbl = new Label
                {
                    Text = m.FriendlyName,
                    Font = ThemePalette.ResolveFont("Segoe UI Variable Text", 8.25f),
                    ForeColor = ThemePalette.TextPrimary,
                    BackColor = ThemePalette.CardBg,
                    Location = new Point(0, i * rowH),
                    Size = new Size((int)(w * 0.56), rowH),
                    TextAlign = ContentAlignment.MiddleLeft,
                    AutoEllipsis = true
                };

                var rightLbl = new Label
                {
                    Text = m.AdvancedColorEnabled ? $"HDR · {m.WhiteScale:F2}×" : "SDR · 1.00×",
                    Font = ThemePalette.ResolveFont("Segoe UI Variable Text", 8.0f, FontStyle.Bold),
                    ForeColor = m.AdvancedColorEnabled ? ThemePalette.AccentGreenSoft : ThemePalette.TextSecondary,
                    BackColor = ThemePalette.CardBg,
                    Location = new Point((int)(w * 0.56), i * rowH),
                    Size = new Size(w - (int)(w * 0.56), rowH),
                    TextAlign = ContentAlignment.MiddleRight
                };

                _miniDisplaysList.Controls.Add(leftLbl);
                _miniDisplaysList.Controls.Add(rightLbl);
            }
        }

        _miniDisplaysList.ResumeLayout(true);
    }

    private void PopulateFullDisplayMeters(List<CapturedMonitorInfo> monitors)
    {
        _displaysCardsHost.SuspendLayout();
        while (_displaysCardsHost.Controls.Count > 0)
        {
            Control c = _displaysCardsHost.Controls[0];
            _displaysCardsHost.Controls.RemoveAt(0);
            c.Dispose();
        }

        int cardW = _displaysCardsHost.Width - (monitors.Count > 3 ? S(20) : S(4));
        if (monitors.Count == 0)
        {
            var empty = new Label
            {
                Text = "No active desktop monitors detected.",
                Font = ThemePalette.ResolveFont("Segoe UI Variable Text", 9.5f),
                ForeColor = ThemePalette.TextSecondary,
                BackColor = ThemePalette.CanvasBg,
                Location = new Point(0, S(8)),
                Size = new Size(cardW, S(30))
            };
            _displaysCardsHost.Controls.Add(empty);
        }
        else
        {
            int y = 0;
            int cardH = S(108);
            int gap = S(12);
            foreach (CapturedMonitorInfo m in monitors)
            {
                var card = new DisplayMeterCard(m)
                {
                    Location = new Point(0, y),
                    Size = new Size(cardW, cardH)
                };
                _displaysCardsHost.Controls.Add(card);
                y += cardH + gap;
            }
        }

        _displaysCardsHost.ResumeLayout(true);
    }

    private void SetColorModeFromUi(ColorMode mode)
    {
        _currentSettings.ColorMode = mode;
        SyncSettingsControlsAndEmit();
    }

    private void SyncSettingsControlsAndEmit()
    {
        _suppressEvents = true;
        try
        {
            SyncAllControlsVisual();
        }
        finally
        {
            _suppressEvents = false;
        }

        SettingsUpdated?.Invoke(_currentSettings, _runAtStartup);
    }

    private void SyncAllControlsVisual()
    {
        _navRail.FixActive = _currentSettings.IsEnabled;
        _heroCard.IsFixEnabled = _currentSettings.IsEnabled;
        _heroCard.CanEditLast = !string.IsNullOrEmpty(_lastSavedPath) && File.Exists(_lastSavedPath);

        var keys = new List<string>();
        if (_currentSettings.OverrideWinShiftS) keys.Add("Win+Shift+S");
        if (_currentSettings.OverridePrintScreen) keys.Add("PrintScreen");
        if (_currentSettings.EnableBackupHotkeyCtrlShiftS) keys.Add("Ctrl+Shift+S");
        _heroCard.ShortcutSummary = keys.Count > 0
            ? $"Intercepting {string.Join(" · ", keys)}"
            : "Active manually via tray or \"Take Screenshot\"";

        bool isExact = _currentSettings.ColorMode == ColorMode.SdrExact;
        _kpiToneCard.ValueText = isExact ? "SDR 1:1" : "Roll-Off";
        _overviewToneSegment.SelectedIndex = isExact ? 0 : 1;
        _settingsToneSegment.SelectedIndex = isExact ? 0 : 1;
        _overviewToneDescLabel.Text = isExact
            ? "Exact 1:1 SDR colors & #FFFFFF"
            : "Smooth roll-off on >0.85 HDR highlights";

        _chipWinShiftS.Checked = _currentSettings.OverrideWinShiftS;
        _chipPrintScreen.Checked = _currentSettings.OverridePrintScreen;
        _chipToast.Checked = _currentSettings.ShowCaptureToast;

        _overviewStartupToggle.Checked = _runAtStartup;

        _setWinShiftSToggle.Checked = _currentSettings.OverrideWinShiftS;
        _setPrintScreenToggle.Checked = _currentSettings.OverridePrintScreen;
        _setCtrlShiftSToggle.Checked = _currentSettings.EnableBackupHotkeyCtrlShiftS;
        _setStartupToggle.Checked = _runAtStartup;
        _setAutoSaveToggle.Checked = _currentSettings.AutoSaveToScreenshotsFolder;
        _setToastToggle.Checked = _currentSettings.ShowCaptureToast;
        _setAutoOpenToggle.Checked = _currentSettings.AutoOpenInSnippingTool;
    }

    private GradientToggleSwitch AddSettingsSwitchRow(
        SoftCardPanel parent,
        string title,
        string caption,
        ref int rowY,
        Action<bool> onChanged)
    {
        var titleLbl = new Label
        {
            Text = title,
            Font = ThemePalette.ResolveFont("Segoe UI Variable Text", 9.0f, FontStyle.Bold),
            ForeColor = ThemePalette.TextPrimary,
            BackColor = ThemePalette.CardBg,
            Location = new Point(28, rowY),
            Size = new Size(248, 20),
            TextAlign = ContentAlignment.MiddleLeft
        };

        var capLbl = new Label
        {
            Text = caption,
            Font = ThemePalette.ResolveFont("Segoe UI Variable Text", 7.75f),
            ForeColor = ThemePalette.TextSecondary,
            BackColor = ThemePalette.CardBg,
            Location = new Point(28, rowY + 20),
            Size = new Size(248, 16),
            TextAlign = ContentAlignment.MiddleLeft
        };

        var sw = new GradientToggleSwitch
        {
            Location = new Point(286, rowY + 7),
            Size = new Size(44, 24)
        };
        sw.CheckedChanged += (_, _) =>
        {
            if (!_suppressEvents)
            {
                onChanged(sw.Checked);
            }
        };

        parent.Controls.Add(titleLbl);
        parent.Controls.Add(capLbl);
        parent.Controls.Add(sw);
        rowY += 56;
        return sw;
    }

    private Label MakeTitleLabel(string text, int x, int y) => new()
    {
        Text = text,
        UseMnemonic = false,
        Font = ThemePalette.ResolveFont("Segoe UI Variable Display Semib", 16.0f, FontStyle.Bold),
        ForeColor = ThemePalette.TextPrimary,
        BackColor = ThemePalette.CanvasBg,
        AutoSize = true,
        Location = new Point(x, y)
    };

    private Label MakeMutedLabel(string text, int x, int y, int w, int h) => new()
    {
        Text = text,
        UseMnemonic = false,
        Font = ThemePalette.ResolveFont("Segoe UI Variable Text", 8.75f),
        ForeColor = ThemePalette.TextSecondary,
        BackColor = ThemePalette.CanvasBg,
        Location = new Point(x, y),
        Size = new Size(w, h)
    };

    private static Label MakeActionLink(string text, int x, int y, int w, Action onClick)
    {
        var lbl = new Label
        {
            Text = text,
            Font = ThemePalette.ResolveFont("Segoe UI Variable Text", 8.25f, FontStyle.Bold),
            ForeColor = ThemePalette.AccentYellowSoft,
            BackColor = ThemePalette.CanvasBg,
            Location = new Point(x, y),
            Size = new Size(w, 20),
            TextAlign = ContentAlignment.MiddleRight,
            Cursor = Cursors.Hand
        };
        lbl.MouseEnter += (_, _) => lbl.ForeColor = ThemePalette.AccentGreenSoft;
        lbl.MouseLeave += (_, _) => lbl.ForeColor = ThemePalette.AccentYellowSoft;
        lbl.Click += (_, _) => onClick();
        return lbl;
    }

    private void AttachDragHandler(Control control)
    {
        control.MouseDown += (_, e) =>
        {
            if (e.Button == MouseButtons.Left && e.Y <= S(64))
            {
                ReleaseCapture();
                SendMessage(Handle, WM_NCLBUTTONDOWN, (IntPtr)HTCAPTION, IntPtr.Zero);
            }
        };
    }

    private void ApplyWindowFrameAttributes()
    {
        try
        {
            int corner = DWMWCP_ROUND;
            DwmSetWindowAttribute(Handle, DWMWA_WINDOW_CORNER_PREFERENCE, ref corner, sizeof(int));

            int border = 0x00342E2E; // #2E2E34 neutral charcoal gray in COLORREF
            DwmSetWindowAttribute(Handle, DWMWA_BORDER_COLOR, ref border, sizeof(int));
        }
        catch
        {
            // Ignore on Windows 10 builds without rounded-corner DWM attribute.
        }
    }

    private static List<FileInfo> CollectRecentScreenshotFiles(int maxCount)
    {
        var files = new List<FileInfo>();
        string[] dirs = [AppSettings.GetScreenshotsFolder(), AppSettings.GetRecentCapturesFolder()];

        foreach (string dir in dirs)
        {
            try
            {
                if (!Directory.Exists(dir)) continue;
                files.AddRange(new DirectoryInfo(dir).GetFiles("Screenshot_*.png"));
            }
            catch
            {
                // Ignore inaccessible directory.
            }
        }

        return files
            .OrderByDescending(f => f.LastWriteTimeUtc)
            .Take(maxCount)
            .ToList();
    }

    private static (Bitmap? Thumb, string Dims) LoadThumbAndDimensions(string filePath)
    {
        try
        {
            byte[] bytes = File.ReadAllBytes(filePath);
            using var ms = new MemoryStream(bytes);
            using var src = new Bitmap(ms);
            string dims = $"{src.Width} × {src.Height} px";

            var thumb = new Bitmap(64, 64, PixelFormat.Format24bppRgb);
            using Graphics g = Graphics.FromImage(thumb);
            g.Clear(ThemePalette.RailBg);
            g.InterpolationMode = InterpolationMode.HighQualityBicubic;

            float scale = Math.Max(64f / src.Width, 64f / src.Height);
            int sw = (int)Math.Round(src.Width * scale);
            int sh = (int)Math.Round(src.Height * scale);
            g.DrawImage(src, (64 - sw) / 2, (64 - sh) / 2, sw, sh);
            return (thumb, dims);
        }
        catch
        {
            return (null, string.Empty);
        }
    }

    private static string FormatRelativeTimestamp(DateTime localTime)
    {
        DateTime today = DateTime.Today;
        if (localTime.Date == today) return $"Today, {localTime:h:mm tt}";
        if (localTime.Date == today.AddDays(-1)) return $"Yesterday, {localTime:h:mm tt}";
        return $"{localTime:MMM d, h:mm tt}";
    }

    private int S(int logicalPx) => (int)Math.Round(logicalPx * (DeviceDpi / 96.0f));

    private void OnDisplaySettingsChanged(object? sender, EventArgs e)
    {
        if (IsHandleCreated && !IsDisposed)
        {
            BeginInvoke(PopulateDisplays);
        }
    }

    protected override void OnDpiChanged(DpiChangedEventArgs e)
    {
        base.OnDpiChanged(e);
        if (IsHandleCreated && !IsDisposed)
        {
            PopulateDisplays();
            RefreshHistory();
        }
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            SystemEvents.DisplaySettingsChanged -= OnDisplaySettingsChanged;
            _appIcon?.Dispose();
        }
        base.Dispose(disposing);
    }
}
