using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using FixScreenshotHDR.Capture;
using FixScreenshotHDR.Config;
using FixScreenshotHDR.Hotkeys;
using FixScreenshotHDR.Integration;
using FixScreenshotHDR.Notifications;
using ColorMode = FixScreenshotHDR.Config.ColorMode;

namespace FixScreenshotHDR.UI;

public sealed class TrayApplicationContext : ApplicationContext
{
    private readonly AppSettings _settings;
    private readonly DxgiScreenCapturer _capturer;
    private readonly GlobalShortcutHook _hotkeyHook;
    private readonly NotifyIcon _notifyIcon;
    private readonly Icon _trayIconActive;
    private readonly Icon _trayIconPaused;
    private readonly ContextMenuStrip _menu;
    private readonly SynchronizationContext _uiSyncContext;
    private readonly EventWaitHandle _externalTriggerEvent;
    private readonly RegisteredWaitHandle _externalTriggerRegistration;
    private readonly EventWaitHandle _showUiEvent;
    private readonly RegisteredWaitHandle _showUiRegistration;
    private readonly EventWaitHandle _shutdownEvent;
    private readonly RegisteredWaitHandle _shutdownRegistration;

    private ToolStripMenuItem _enabledMenuItem = null!;
    private ToolStripMenuItem _editLastSnipItem = null!;
    private ToolStripMenuItem _monitorsHeaderItem = null!;
    private ToolStripMenuItem _modeSdrExactItem = null!;
    private ToolStripMenuItem _modeRollOffItem = null!;
    private ToolStripMenuItem _overrideWinShiftSItem = null!;
    private ToolStripMenuItem _overridePrintScreenItem = null!;
    private ToolStripMenuItem _backupCtrlShiftSItem = null!;
    private ToolStripMenuItem _autoSaveItem = null!;
    private ToolStripMenuItem _showToastItem = null!;
    private ToolStripMenuItem _autoOpenEditorItem = null!;
    private ToolStripMenuItem _runAtStartupItem = null!;

    private CaptureToastForm? _activeToast;
    private MainForm? _mainForm;
    private string? _lastSavedImagePath;
    private bool _lastSavedIsTemporary;
    private bool _isSnipInProgress;
    private bool _disposed;

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool DestroyIcon(IntPtr hIcon);

    public TrayApplicationContext(string desktopName, bool startMinimized = false)
    {
        _uiSyncContext = SynchronizationContext.Current ?? new WindowsFormsSynchronizationContext();
        _settings = AppSettings.Load();
        _capturer = new DxgiScreenCapturer();

        _trayIconActive = CreateTrayIcon(active: true);
        _trayIconPaused = CreateTrayIcon(active: false);
        _menu = BuildMenu();

        _notifyIcon = new NotifyIcon
        {
            Icon = _settings.IsEnabled ? _trayIconActive : _trayIconPaused,
            Text = _settings.IsEnabled
                ? "FixScreenshotHDR (Active - Win+Shift+S / PrtSc)"
                : "FixScreenshotHDR (Paused / OFF)",
            ContextMenuStrip = _menu,
            Visible = true
        };

        _notifyIcon.MouseClick += (_, e) =>
        {
            if (e.Button == MouseButtons.Left)
            {
                ShowMainWindow();
            }
        };

        _hotkeyHook = new GlobalShortcutHook(() => BeginSnip(delayMs: 0), startEnabled: _settings.IsEnabled);
        ApplyShortcutConfig();

        try
        {
            WindowsToastRegistrar.EnsureRegistered();
        }
        catch
        {
            // Keep running even if Start Menu shortcut creation is blocked by policy.
        }
        WindowsToastService.StartActivatorServer();

        string triggerEventName = $@"Local\FixScreenshotHDR_Trigger_{desktopName}";
        _externalTriggerEvent = new EventWaitHandle(false, EventResetMode.AutoReset, triggerEventName);
        _externalTriggerRegistration = ThreadPool.RegisterWaitForSingleObject(
            _externalTriggerEvent,
            (_, _) => _uiSyncContext.Post(_ => BeginSnip(delayMs: 0), null),
            null,
            Timeout.Infinite,
            executeOnlyOnce: false);

        string showUiEventName = $@"Local\FixScreenshotHDR_ShowUI_{desktopName}";
        _showUiEvent = new EventWaitHandle(false, EventResetMode.AutoReset, showUiEventName);
        _showUiRegistration = ThreadPool.RegisterWaitForSingleObject(
            _showUiEvent,
            (_, _) => _uiSyncContext.Post(_ => ShowMainWindow(), null),
            null,
            Timeout.Infinite,
            executeOnlyOnce: false);

        _shutdownEvent = new EventWaitHandle(false, EventResetMode.AutoReset, @"Local\FixScreenshotHDR_Shutdown");
        _shutdownRegistration = ThreadPool.RegisterWaitForSingleObject(
            _shutdownEvent,
            (_, _) => _uiSyncContext.Post(_ => ExitThread(), null),
            null,
            Timeout.Infinite,
            executeOnlyOnce: true);

        if (!startMinimized)
        {
            if (!_settings.FirstRunNotificationShown)
            {
                _settings.FirstRunNotificationShown = true;
                _settings.Save();
            }
            ShowMainWindow();
        }
        else if (!_settings.FirstRunNotificationShown)
        {
            _settings.FirstRunNotificationShown = true;
            _settings.Save();
            _notifyIcon.ShowBalloonTip(
                3000,
                "FixScreenshotHDR Active",
                "Win+Shift+S and PrintScreen now capture SDR-normalized screenshots in HDR mode.",
                ToolTipIcon.Info);
        }
    }

    private ContextMenuStrip BuildMenu()
    {
        var menu = new ContextMenuStrip
        {
            Renderer = new IndigoToolStripRenderer(),
            ForeColor = ThemePalette.TextPrimary,
            BackColor = ThemePalette.CardBg,
            ShowImageMargin = true,
            Font = ThemePalette.ResolveFont("Segoe UI Variable Text", 9.25f)
        };

        var openUiItem = new ToolStripMenuItem("Open FixScreenshotHDR") { Font = new Font("Segoe UI", 9.5f, FontStyle.Bold) };
        openUiItem.Click += (_, _) => ShowMainWindow();
        menu.Items.Add(openUiItem);

        _enabledMenuItem = new ToolStripMenuItem("HDR Fix Enabled (ON / OFF)");
        _enabledMenuItem.Click += (_, _) => SetMasterEnabled(!_settings.IsEnabled);
        menu.Items.Add(_enabledMenuItem);

        menu.Items.Add(new ToolStripSeparator());

        var snipItem = new ToolStripMenuItem("Snip Now (Win+Shift+S)");
        snipItem.Click += (_, _) => BeginSnip(delayMs: 90);
        menu.Items.Add(snipItem);

        _editLastSnipItem = new ToolStripMenuItem("Edit Last Snip in Snipping Tool") { Enabled = false };
        _editLastSnipItem.Click += (_, _) => SnippingToolLauncher.OpenInEditor(_lastSavedImagePath, _lastSavedIsTemporary);
        menu.Items.Add(_editLastSnipItem);

        menu.Items.Add(new ToolStripSeparator());

        _monitorsHeaderItem = new ToolStripMenuItem("Monitors: Probing...") { Enabled = false };
        menu.Items.Add(_monitorsHeaderItem);

        var colorModeMenu = new ToolStripMenuItem("Color Tone Mode");
        _modeSdrExactItem = new ToolStripMenuItem("SDR-Exact (1:1 White Level)");
        _modeSdrExactItem.Click += (_, _) =>
        {
            _settings.ColorMode = ColorMode.SdrExact;
            _settings.Save();
            SyncMenuChecks();
            SyncMainForm();
        };

        _modeRollOffItem = new ToolStripMenuItem("HDR Highlight Roll-Off (Games/Video)");
        _modeRollOffItem.Click += (_, _) =>
        {
            _settings.ColorMode = ColorMode.HdrHighlightRollOff;
            _settings.Save();
            SyncMenuChecks();
            SyncMainForm();
        };

        colorModeMenu.DropDownItems.Add(_modeSdrExactItem);
        colorModeMenu.DropDownItems.Add(_modeRollOffItem);
        menu.Items.Add(colorModeMenu);

        menu.Items.Add(new ToolStripSeparator());

        _overrideWinShiftSItem = new ToolStripMenuItem("Override Win + Shift + S");
        _overrideWinShiftSItem.Click += (_, _) =>
        {
            _settings.OverrideWinShiftS = !_settings.OverrideWinShiftS;
            _settings.Save();
            ApplyShortcutConfig();
            SyncMenuChecks();
            SyncMainForm();
        };

        _overridePrintScreenItem = new ToolStripMenuItem("Override Print Screen");
        _overridePrintScreenItem.Click += (_, _) =>
        {
            _settings.OverridePrintScreen = !_settings.OverridePrintScreen;
            _settings.Save();
            ApplyShortcutConfig();
            SyncMenuChecks();
            SyncMainForm();
        };

        _backupCtrlShiftSItem = new ToolStripMenuItem("Backup Hotkey Ctrl + Shift + S");
        _backupCtrlShiftSItem.Click += (_, _) =>
        {
            _settings.EnableBackupHotkeyCtrlShiftS = !_settings.EnableBackupHotkeyCtrlShiftS;
            _settings.Save();
            ApplyShortcutConfig();
            SyncMenuChecks();
            SyncMainForm();
        };

        menu.Items.Add(_overrideWinShiftSItem);
        menu.Items.Add(_overridePrintScreenItem);
        menu.Items.Add(_backupCtrlShiftSItem);

        menu.Items.Add(new ToolStripSeparator());

        _autoSaveItem = new ToolStripMenuItem("Auto-Save to Pictures\\Screenshots");
        _autoSaveItem.Click += (_, _) =>
        {
            _settings.AutoSaveToScreenshotsFolder = !_settings.AutoSaveToScreenshotsFolder;
            _settings.Save();
            SyncMenuChecks();
            SyncMainForm();
        };

        var openFolderItem = new ToolStripMenuItem("Open Screenshots Folder");
        openFolderItem.Click += (_, _) => OpenScreenshotsFolder();

        _showToastItem = new ToolStripMenuItem("Show Windows Notification (Action Center)");
        _showToastItem.Click += (_, _) =>
        {
            _settings.ShowCaptureToast = !_settings.ShowCaptureToast;
            _settings.Save();
            SyncMenuChecks();
            SyncMainForm();
        };

        _autoOpenEditorItem = new ToolStripMenuItem("Auto-Open in Snipping Tool Editor");
        _autoOpenEditorItem.Click += (_, _) =>
        {
            _settings.AutoOpenInSnippingTool = !_settings.AutoOpenInSnippingTool;
            _settings.Save();
            SyncMenuChecks();
            SyncMainForm();
        };

        _runAtStartupItem = new ToolStripMenuItem("Start with Windows");
        _runAtStartupItem.Click += (_, _) =>
        {
            bool next = !AppSettings.IsRunAtStartupEnabled();
            AppSettings.SetRunAtStartup(next);
            SyncMenuChecks();
            SyncMainForm();
        };

        menu.Items.Add(_autoSaveItem);
        menu.Items.Add(openFolderItem);
        menu.Items.Add(_showToastItem);
        menu.Items.Add(_autoOpenEditorItem);
        menu.Items.Add(_runAtStartupItem);

        menu.Items.Add(new ToolStripSeparator());

        var exitItem = new ToolStripMenuItem("Exit");
        exitItem.Click += (_, _) => ExitThread();
        menu.Items.Add(exitItem);

        menu.Opening += (_, _) => RefreshMonitorsMenuText();
        SyncMenuChecks();

        return menu;
    }

    private void SyncMenuChecks()
    {
        _enabledMenuItem.Checked = _settings.IsEnabled;
        _modeSdrExactItem.Checked = _settings.ColorMode == ColorMode.SdrExact;
        _modeRollOffItem.Checked = _settings.ColorMode == ColorMode.HdrHighlightRollOff;
        _overrideWinShiftSItem.Checked = _settings.OverrideWinShiftS;
        _overridePrintScreenItem.Checked = _settings.OverridePrintScreen;
        _backupCtrlShiftSItem.Checked = _settings.EnableBackupHotkeyCtrlShiftS;
        _autoSaveItem.Checked = _settings.AutoSaveToScreenshotsFolder;
        _showToastItem.Checked = _settings.ShowCaptureToast;
        _autoOpenEditorItem.Checked = _settings.AutoOpenInSnippingTool;
        _runAtStartupItem.Checked = AppSettings.IsRunAtStartupEnabled();
        _editLastSnipItem.Enabled = !string.IsNullOrEmpty(_lastSavedImagePath) && File.Exists(_lastSavedImagePath);
    }

    private void SetMasterEnabled(bool enabled)
    {
        _settings.IsEnabled = enabled;
        _settings.Save();

        _hotkeyHook.SetEnabled(enabled);
        _notifyIcon.Icon = enabled ? _trayIconActive : _trayIconPaused;
        _notifyIcon.Text = enabled
            ? "FixScreenshotHDR (Active - Win+Shift+S / PrtSc)"
            : "FixScreenshotHDR (Paused / OFF)";

        SyncMenuChecks();
        SyncMainForm();
    }

    private void ShowMainWindow()
    {
        if (_disposed)
        {
            return;
        }

        if (_mainForm is null || _mainForm.IsDisposed)
        {
            _mainForm = CreateMainForm();
        }

        _mainForm.RefreshFromState(_settings, AppSettings.IsRunAtStartupEnabled(), _lastSavedImagePath);
        _mainForm.PopulateDisplays();

        if (!_mainForm.Visible)
        {
            _mainForm.Show();
        }

        if (_mainForm.WindowState == FormWindowState.Minimized)
        {
            _mainForm.WindowState = FormWindowState.Normal;
        }

        _mainForm.Activate();
        _mainForm.BringToFront();
    }

    private void SyncMainForm()
    {
        if (_mainForm is not null && !_mainForm.IsDisposed)
        {
            _mainForm.RefreshFromState(_settings, AppSettings.IsRunAtStartupEnabled(), _lastSavedImagePath);
        }
    }

    private MainForm CreateMainForm()
    {
        var form = new MainForm();
        form.MasterEnabledToggled += enabled => SetMasterEnabled(enabled);
        form.SnipRequested += () => BeginSnip(delayMs: 180, invokedFromMainForm: true);
        form.EditLastRequested += () => SnippingToolLauncher.OpenInEditor(_lastSavedImagePath, _lastSavedIsTemporary);
        form.OpenScreenshotsFolderRequested += OpenScreenshotsFolder;
        form.QuitRequested += ExitThread;
        form.SettingsUpdated += ApplyUpdatedSettingsFromForm;
        return form;
    }

    private void ApplyUpdatedSettingsFromForm(AppSettings updated, bool runAtStartup)
    {
        _settings.ColorMode = updated.ColorMode;
        _settings.OverrideWinShiftS = updated.OverrideWinShiftS;
        _settings.OverridePrintScreen = updated.OverridePrintScreen;
        _settings.EnableBackupHotkeyCtrlShiftS = updated.EnableBackupHotkeyCtrlShiftS;
        _settings.AutoSaveToScreenshotsFolder = updated.AutoSaveToScreenshotsFolder;
        _settings.ShowCaptureToast = updated.ShowCaptureToast;
        _settings.AutoOpenInSnippingTool = updated.AutoOpenInSnippingTool;
        _settings.Save();

        ApplyShortcutConfig();

        if (AppSettings.IsRunAtStartupEnabled() != runAtStartup)
        {
            AppSettings.SetRunAtStartup(runAtStartup);
        }

        SyncMenuChecks();
    }

    private void RefreshMonitorsMenuText()
    {
        try
        {
            var monitors = DxgiScreenCapturer.ProbeMonitors();
            if (monitors.Count == 0)
            {
                _monitorsHeaderItem.Text = "Monitors: None detected";
            }
            else
            {
                var parts = monitors.Select(m =>
                    m.AdvancedColorEnabled
                        ? $"{m.FriendlyName}: HDR {m.WhiteScale:F2}x ({m.SdrWhiteNits:F0} nits)"
                        : $"{m.FriendlyName}: SDR");
                _monitorsHeaderItem.Text = string.Join("  |  ", parts);
            }
        }
        catch
        {
            _monitorsHeaderItem.Text = "Monitors: Active";
        }

        SyncMenuChecks();
    }

    private void ApplyShortcutConfig()
    {
        _hotkeyHook.ApplySettings(
            _settings.OverrideWinShiftS,
            _settings.OverridePrintScreen,
            _settings.EnableBackupHotkeyCtrlShiftS);
    }

    private async void BeginSnip(int delayMs, bool invokedFromMainForm = false)
    {
        if (_isSnipInProgress || _disposed)
        {
            return;
        }

        _isSnipInProgress = true;
        bool restoreMainForm = invokedFromMainForm && _mainForm is { Visible: true };
        try
        {
            _menu.Close();
            if (restoreMainForm)
            {
                _mainForm!.Hide();
            }

            if (delayMs > 0)
            {
                await Task.Delay(delayMs);
            }

            List<Rectangle> windowSnapshot = DxgiScreenCapturer.CaptureWindowBoundsSnapshot();
            using CaptureResult capture = _capturer.CaptureVirtualDesktop(_settings.ColorMode);

            using var overlay = new SnipOverlayForm(
                capture.Canvas,
                capture.VirtualBounds,
                capture.Monitors,
                windowSnapshot);

            if (overlay.ShowDialog() == DialogResult.OK &&
                overlay.SelectedScreenRegion.Width > 0 &&
                overlay.SelectedScreenRegion.Height > 0)
            {
                Rectangle sel = overlay.SelectedScreenRegion;
                Rectangle cropRect = new(
                    sel.Left - capture.VirtualBounds.Left,
                    sel.Top - capture.VirtualBounds.Top,
                    sel.Width,
                    sel.Height);

                using Bitmap cropped = CropOpaqueBitmap(capture.Canvas, cropRect);
                byte[] pngBytes = EncodePng(cropped);

                CopyPngAndBitmapToClipboard(cropped, pngBytes);

                bool isTemporary = !_settings.AutoSaveToScreenshotsFolder;
                string savedPath = isTemporary
                    ? SavePngToPath(pngBytes, AppSettings.GetRecentCapturesFolder(), AppSettings.BuildRecentTempCapturePath())
                    : SavePngToPath(pngBytes, AppSettings.GetScreenshotsFolder(), AppSettings.BuildScreenshotFilePath());
                _lastSavedImagePath = savedPath;
                _lastSavedIsTemporary = isTemporary;
                SyncMenuChecks();
                SyncMainForm();

                if (_settings.AutoOpenInSnippingTool)
                {
                    SnippingToolLauncher.OpenInEditor(savedPath, isTemporary);
                }

                if (_settings.ShowCaptureToast)
                {
                    if (!WindowsToastService.TryShowCaptureToast(cropped, savedPath, isTemporary))
                    {
                        ShowToast(cropped, savedPath, sel, capture.CaptureMilliseconds, isTemporary);
                    }
                }
            }
        }
        catch (Exception ex)
        {
            _notifyIcon.ShowBalloonTip(
                3500,
                "FixScreenshotHDR Capture Error",
                ex.Message,
                ToolTipIcon.Error);
        }
        finally
        {
            _isSnipInProgress = false;
            if (restoreMainForm && !_disposed && _mainForm is not null && !_mainForm.IsDisposed)
            {
                _mainForm.RefreshFromState(_settings, AppSettings.IsRunAtStartupEnabled(), _lastSavedImagePath);
                _mainForm.Show();
                _mainForm.Activate();
            }
            GC.Collect(2, GCCollectionMode.Optimized, false);
        }
    }

    private static Bitmap CropOpaqueBitmap(Bitmap source, Rectangle cropRect)
    {
        var dest = new Bitmap(cropRect.Width, cropRect.Height, PixelFormat.Format24bppRgb);
        using Graphics g = Graphics.FromImage(dest);
        g.CompositingMode = CompositingMode.SourceCopy;
        g.InterpolationMode = InterpolationMode.NearestNeighbor;
        g.DrawImage(
            source,
            new Rectangle(0, 0, cropRect.Width, cropRect.Height),
            cropRect,
            GraphicsUnit.Pixel);
        return dest;
    }

    private static byte[] EncodePng(Bitmap bitmap)
    {
        using var ms = new MemoryStream();
        bitmap.Save(ms, ImageFormat.Png);
        return ms.ToArray();
    }

    private static void CopyPngAndBitmapToClipboard(Bitmap bitmap, byte[] pngBytes)
    {
        for (int attempt = 0; attempt < 5; attempt++)
        {
            try
            {
                var dataObj = new DataObject();
                dataObj.SetImage(bitmap);
                using var pngStream = new MemoryStream(pngBytes, writable: false);
                dataObj.SetData("PNG", false, pngStream);
                Clipboard.SetDataObject(dataObj, copy: true);
                return;
            }
            catch (ExternalException)
            {
                Thread.Sleep(15);
            }
        }
    }

    private static string SavePngToPath(byte[] pngBytes, string folder, string path)
    {
        Directory.CreateDirectory(folder);
        File.WriteAllBytes(path, pngBytes);
        return path;
    }

    private void ShowToast(Bitmap cropped, string? savedPath, Rectangle selectionScreenBounds, double captureMs, bool isTemporary)
    {
        _activeToast?.Close();
        _activeToast?.Dispose();

        _activeToast = new CaptureToastForm(cropped, savedPath, selectionScreenBounds, captureMs, isTemporary);
        _activeToast.FormClosed += (_, _) =>
        {
            _activeToast?.Dispose();
            _activeToast = null;
        };
        _activeToast.Show();
    }

    private static void OpenScreenshotsFolder()
    {
        try
        {
            string folder = AppSettings.GetScreenshotsFolder();
            Directory.CreateDirectory(folder);
            Process.Start(new ProcessStartInfo
            {
                FileName = folder,
                UseShellExecute = true
            });
        }
        catch
        {
            // Ignore shell launch errors.
        }
    }

    private static Icon CreateTrayIcon(bool active)
    {
        using Bitmap bmp = ThemePalette.CreateBrandLogoBitmap(32, active);
        IntPtr hIcon = bmp.GetHicon();
        try
        {
            using Icon temp = Icon.FromHandle(hIcon);
            return (Icon)temp.Clone();
        }
        finally
        {
            DestroyIcon(hIcon);
        }
    }

    protected override void Dispose(bool disposing)
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        if (disposing)
        {
            WindowsToastService.StopActivatorServer();
            _shutdownRegistration.Unregister(null);
            _shutdownEvent.Dispose();
            _showUiRegistration.Unregister(null);
            _showUiEvent.Dispose();
            _externalTriggerRegistration.Unregister(null);
            _externalTriggerEvent.Dispose();
            _hotkeyHook.Dispose();
            _mainForm?.ForceClose();
            _mainForm?.Dispose();
            _notifyIcon.Visible = false;
            _notifyIcon.Dispose();
            _menu.Dispose();
            _trayIconActive.Dispose();
            _trayIconPaused.Dispose();
            _activeToast?.Dispose();
            _capturer.Dispose();
        }

        base.Dispose(disposing);
    }

    private sealed class IndigoColorTable : ProfessionalColorTable
    {
        private static readonly Color Bg = ThemePalette.CardBg;
        private static readonly Color Hover = ThemePalette.CardBgAlt;
        private static readonly Color Border = ThemePalette.Divider;
        private static readonly Color CheckBg = Color.FromArgb(46, 163, 230, 53);

        public override Color ToolStripDropDownBackground => Bg;
        public override Color ImageMarginGradientBegin => Bg;
        public override Color ImageMarginGradientMiddle => Bg;
        public override Color ImageMarginGradientEnd => Bg;
        public override Color MenuBorder => Border;
        public override Color MenuItemBorder => Color.FromArgb(140, 250, 204, 21);
        public override Color MenuItemSelected => Hover;
        public override Color MenuItemSelectedGradientBegin => Hover;
        public override Color MenuItemSelectedGradientEnd => Hover;
        public override Color SeparatorDark => Border;
        public override Color SeparatorLight => Border;
        public override Color CheckBackground => CheckBg;
        public override Color CheckSelectedBackground => CheckBg;
        public override Color CheckPressedBackground => CheckBg;
    }

    private sealed class IndigoToolStripRenderer : ToolStripProfessionalRenderer
    {
        public IndigoToolStripRenderer() : base(new IndigoColorTable()) { }

        protected override void OnRenderItemText(ToolStripItemTextRenderEventArgs e)
        {
            e.TextColor = e.Item.Enabled ? ThemePalette.TextPrimary : ThemePalette.TextSecondary;
            base.OnRenderItemText(e);
        }

        protected override void OnRenderItemCheck(ToolStripItemImageRenderEventArgs e)
        {
            Graphics g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            Rectangle r = e.ImageRectangle;
            using var pen = new Pen(ThemePalette.AccentYellow, 2.0f)
            {
                StartCap = LineCap.Round,
                EndCap = LineCap.Round,
                LineJoin = LineJoin.Round
            };
            g.DrawLines(pen, new[]
            {
                new Point(r.Left + 4, r.Top + r.Height / 2),
                new Point(r.Left + r.Width / 2 - 1, r.Bottom - 5),
                new Point(r.Right - 3, r.Top + 4)
            });
        }
    }
}
