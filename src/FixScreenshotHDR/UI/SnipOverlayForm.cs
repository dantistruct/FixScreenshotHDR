using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using FixScreenshotHDR.Capture;

namespace FixScreenshotHDR.UI;

public enum SnipMode
{
    Region,
    Window,
    Screen
}

public readonly record struct OverlayBenchmarkResult(
    double SetupMs,
    double AvgDragFrameMs,
    Color InteriorPixel,
    Color RestoredOutsidePixel,
    Color BorderPixel,
    Color OuterBorderPixel);

public sealed class SnipOverlayForm : Form
{
    private const int WM_ERASEBKGND = 0x0014;
    private const int WM_DPICHANGED = 0x02E0;
    private const int WM_APP_PRESENT = 0x8001;
    private const int ENUM_CURRENT_SETTINGS = -1;
    private const uint SWP_SHOWWINDOW = 0x0040;
    private const uint SRCCOPY = 0x00CC0020;
    private const uint BI_RGB = 0;
    private const uint DIB_RGB_COLORS = 0;
    private const uint CREATE_WAITABLE_TIMER_HIGH_RESOLUTION = 0x00000002;
    private const uint TIMER_ALL_ACCESS = 0x001F0003;
    private const uint INFINITE = 0xFFFFFFFF;

    private sealed record ToolbarButton(string Id, string Label, Rectangle Bounds, SnipMode? Mode);
    private sealed record MonitorRefreshInfo(Rectangle ClientBounds, int RefreshHz);

    private readonly Bitmap _desktopBitmap;
    private readonly Rectangle _virtualBounds;
    private readonly IReadOnlyList<CapturedMonitorInfo> _monitors;
    private readonly IReadOnlyList<Rectangle> _windowBounds;
    private readonly int _surfaceWidth;
    private readonly int _surfaceHeight;
    private readonly Rectangle _surfaceBounds;
    private readonly MonitorRefreshInfo[] _monitorRefreshList;
    private readonly int _maxRefreshHz;

    private readonly Font _toolbarFont = new("Segoe UI", 9.5f, FontStyle.Regular, GraphicsUnit.Point);
    private readonly Font _dimFont = new("Segoe UI", 9.0f, FontStyle.Bold, GraphicsUnit.Point);

    // Pre-allocated native GDI DIB surfaces (Bright original, Neutral dimmed, Persistent backbuffer).
    private IntPtr _brightMemDc;
    private IntPtr _brightDib;
    private IntPtr _brightOldBmp;
    private IntPtr _brightBits;

    private IntPtr _dimmedMemDc;
    private IntPtr _dimmedDib;
    private IntPtr _dimmedOldBmp;
    private IntPtr _dimmedBits;

    private IntPtr _backBufferDc;
    private IntPtr _backBufferDib;
    private IntPtr _backBufferOldBmp;
    private IntPtr _backBufferBits;

    private IntPtr _outerBorderBrush;
    private IntPtr _whiteBorderBrush;
    private bool _nativeCleanedUp;

    // Coalesced DWM VBlank / High-Resolution VSync pacing state.
    private readonly ManualResetEvent _dirtyWakeEvent = new(false);
    private Thread? _pacerThread;
    private IntPtr _overlayHwnd;
    private int _frameDirty;
    private int _presentPosted;
    private int _pacerStopRequested;
    private int _targetRefreshHz = 60;
    private int _dragStartMonitorHz = 60;

    // Interactive selection and dirty-rect tracking state.
    private SnipMode _mode = SnipMode.Region;
    private bool _isDragging;
    private Point _dragStartClient;
    private Point _dragCurrentClient;
    private Rectangle _hoveredWindowClient;
    private Rectangle _hoveredMonitorClient;
    private Rectangle _toolbarRectClient;
    private List<ToolbarButton> _toolbarButtons = new();
    private string? _hoveredButtonId;

    private Rectangle _paintedSelection;
    private Rectangle _paintedPill;
    private string _paintedPillText = string.Empty;
    private bool _paintedToolbar;
    private bool _toolbarDirty = true;
    private readonly List<Rectangle> _dirtyRects = new(16);

    public Rectangle SelectedScreenRegion { get; private set; }
    public int ActiveTargetRefreshHz => Volatile.Read(ref _targetRefreshHz);
    public int MaxMonitorRefreshHz => _maxRefreshHz;

    #region Native Interop

    [StructLayout(LayoutKind.Sequential)]
    private struct BITMAPINFOHEADER
    {
        public uint biSize;
        public int biWidth;
        public int biHeight;
        public ushort biPlanes;
        public ushort biBitCount;
        public uint biCompression;
        public uint biSizeImage;
        public int biXPelsPerMeter;
        public int biYPelsPerMeter;
        public uint biClrUsed;
        public uint biClrImportant;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct RECT
    {
        public int Left;
        public int Top;
        public int Right;
        public int Bottom;

        public RECT(int left, int top, int right, int bottom)
        {
            Left = left;
            Top = top;
            Right = right;
            Bottom = bottom;
        }
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct DEVMODE
    {
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)]
        public string dmDeviceName;
        public ushort dmSpecVersion;
        public ushort dmDriverVersion;
        public ushort dmSize;
        public ushort dmDriverExtra;
        public uint dmFields;
        public int dmPositionX;
        public int dmPositionY;
        public uint dmDisplayOrientation;
        public uint dmDisplayFixedOutput;
        public short dmColor;
        public short dmDuplex;
        public short dmYResolution;
        public short dmTTOption;
        public short dmCollate;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)]
        public string dmFormName;
        public ushort dmLogPixels;
        public uint dmBitsPerPel;
        public uint dmPelsWidth;
        public uint dmPelsHeight;
        public uint dmDisplayFlags;
        public uint dmDisplayFrequency;
        public uint dmICMMethod;
        public uint dmICMIntent;
        public uint dmMediaType;
        public uint dmDitherType;
        public uint dmReserved1;
        public uint dmReserved2;
        public uint dmPanningWidth;
        public uint dmPanningHeight;
    }

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool SetWindowPos(IntPtr hWnd, IntPtr hWndInsertAfter, int x, int y, int cx, int cy, uint uFlags);

    [DllImport("user32.dll")]
    private static extern bool SetForegroundWindow(IntPtr hWnd);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern bool EnumDisplaySettings(string? lpszDeviceName, int iModeNum, ref DEVMODE lpDevMode);

    [DllImport("user32.dll")]
    private static extern IntPtr GetDC(IntPtr hWnd);

    [DllImport("user32.dll")]
    private static extern int ReleaseDC(IntPtr hWnd, IntPtr hDC);

    [DllImport("user32.dll")]
    private static extern bool PostMessage(IntPtr hWnd, int msg, IntPtr wParam, IntPtr lParam);

    [DllImport("user32.dll")]
    private static extern int FillRect(IntPtr hDC, ref RECT lprc, IntPtr hbr);

    [DllImport("gdi32.dll")]
    private static extern IntPtr CreateCompatibleDC(IntPtr hdc);

    [DllImport("gdi32.dll")]
    private static extern bool DeleteDC(IntPtr hdc);

    [DllImport("gdi32.dll")]
    private static extern IntPtr CreateDIBSection(
        IntPtr hdc,
        ref BITMAPINFOHEADER pbmi,
        uint usage,
        out IntPtr ppvBits,
        IntPtr hSection,
        uint offset);

    [DllImport("gdi32.dll")]
    private static extern IntPtr SelectObject(IntPtr hdc, IntPtr hgdiobj);

    [DllImport("gdi32.dll")]
    private static extern bool DeleteObject(IntPtr hObject);

    [DllImport("gdi32.dll")]
    private static extern IntPtr CreateSolidBrush(uint crColor);

    [DllImport("gdi32.dll")]
    private static extern bool BitBlt(
        IntPtr hdc,
        int x,
        int y,
        int cx,
        int cy,
        IntPtr hdcSrc,
        int x1,
        int y1,
        uint rop);

    [DllImport("gdi32.dll")]
    private static extern bool GdiFlush();

    [DllImport("dwmapi.dll")]
    private static extern int DwmFlush();

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr CreateWaitableTimerExW(
        IntPtr lpTimerAttributes,
        string? lpTimerName,
        uint dwFlags,
        uint dwDesiredAccess);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool SetWaitableTimer(
        IntPtr hTimer,
        in long pDueTime,
        int lPeriod,
        IntPtr pfnCompletionRoutine,
        IntPtr lpArgToCompletionRoutine,
        bool fResume);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern uint WaitForSingleObject(IntPtr hHandle, uint dwMilliseconds);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool CloseHandle(IntPtr hObject);

    #endregion

    public SnipOverlayForm(
        Bitmap desktopBitmap,
        Rectangle virtualBounds,
        IReadOnlyList<CapturedMonitorInfo> monitors,
        IReadOnlyList<Rectangle> windowBounds)
    {
        _desktopBitmap = desktopBitmap;
        _virtualBounds = virtualBounds;
        _monitors = monitors;
        _windowBounds = windowBounds;
        _surfaceWidth = Math.Max(1, virtualBounds.Width);
        _surfaceHeight = Math.Max(1, virtualBounds.Height);
        _surfaceBounds = new Rectangle(0, 0, _surfaceWidth, _surfaceHeight);

        (_monitorRefreshList, _maxRefreshHz) = BuildMonitorRefreshList(monitors);

        FormBorderStyle = FormBorderStyle.None;
        StartPosition = FormStartPosition.Manual;
        AutoScaleMode = AutoScaleMode.None;
        ShowInTaskbar = false;
        TopMost = true;
        KeyPreview = true;
        DoubleBuffered = false;
        Cursor = Cursors.Cross;
        Bounds = virtualBounds;

        SetStyle(
            ControlStyles.AllPaintingInWmPaint |
            ControlStyles.UserPaint |
            ControlStyles.Opaque,
            true);
        SetStyle(ControlStyles.OptimizedDoubleBuffer, false);

        InitializeNativeSurfaces();

        Point initialCursor = ClampToSurface(PointToClient(Cursor.Position));
        int initialHz = LookupRefreshHz(initialCursor);
        _dragStartMonitorHz = initialHz;
        Volatile.Write(ref _targetRefreshHz, initialHz);

        LayoutToolbarForPoint(Cursor.Position);
        UpdateHoverTargets(initialCursor);
        RenderInitialBackBuffer();
    }

    /// <summary>
    /// Applies a pure neutral slight-gray darkening transform matching Color.FromArgb(104, 18, 18, 18)
    /// uniformly to every RGB channel (zero blue tint; preserves R == G == B on neutral grays).
    /// </summary>
    public static byte DimChannel(byte value) => (byte)((value * 152 + 1872 + 128) >> 8);

    /// <summary>
    /// Queries Windows display settings for the monitor's current refresh rate in Hz (clamped 60–500 Hz).
    /// </summary>
    public static int QueryMonitorRefreshHz(string? deviceName)
    {
        if (string.IsNullOrWhiteSpace(deviceName))
        {
            return 60;
        }

        var dm = new DEVMODE
        {
            dmDeviceName = string.Empty,
            dmFormName = string.Empty,
            dmSize = (ushort)Marshal.SizeOf<DEVMODE>()
        };

        if (EnumDisplaySettings(deviceName, ENUM_CURRENT_SETTINGS, ref dm) &&
            dm.dmDisplayFrequency >= 24)
        {
            return Math.Clamp((int)dm.dmDisplayFrequency, 60, 500);
        }

        return 60;
    }

    private (MonitorRefreshInfo[] List, int MaxHz) BuildMonitorRefreshList(IReadOnlyList<CapturedMonitorInfo> monitors)
    {
        if (monitors.Count == 0)
        {
            return ([new MonitorRefreshInfo(_surfaceBounds, 60)], 60);
        }

        var list = new MonitorRefreshInfo[monitors.Count];
        int maxHz = 60;
        for (int i = 0; i < monitors.Count; i++)
        {
            int hz = QueryMonitorRefreshHz(monitors[i].DeviceName);
            if (hz > maxHz)
            {
                maxHz = hz;
            }
            list[i] = new MonitorRefreshInfo(ScreenToClientRect(monitors[i].Bounds), hz);
        }

        return (list, maxHz);
    }

    private int LookupRefreshHz(Point clientPt)
    {
        int x = Math.Clamp(clientPt.X, 0, _surfaceWidth - 1);
        int y = Math.Clamp(clientPt.Y, 0, _surfaceHeight - 1);
        foreach (var mon in _monitorRefreshList)
        {
            if (mon.ClientBounds.Contains(x, y))
            {
                return mon.RefreshHz;
            }
        }
        return _maxRefreshHz;
    }

    private unsafe void InitializeNativeSurfaces()
    {
        IntPtr screenDc = GetDC(IntPtr.Zero);
        if (screenDc == IntPtr.Zero)
        {
            throw new InvalidOperationException("Failed to acquire screen DC for SnipOverlayForm.");
        }

        try
        {
            (_brightMemDc, _brightDib, _brightOldBmp, _brightBits) = CreateSurfaceDib(screenDc);
            (_dimmedMemDc, _dimmedDib, _dimmedOldBmp, _dimmedBits) = CreateSurfaceDib(screenDc);
            (_backBufferDc, _backBufferDib, _backBufferOldBmp, _backBufferBits) = CreateSurfaceDib(screenDc);
        }
        finally
        {
            ReleaseDC(IntPtr.Zero, screenDc);
        }

        _outerBorderBrush = CreateSolidBrush(0x00222222); // Neutral dark #222222 contrast border
        _whiteBorderBrush = CreateSolidBrush(0x00FFFFFF); // Neutral pure white #FFFFFF selection border

        BitmapData srcData = _desktopBitmap.LockBits(
            new Rectangle(0, 0, Math.Min(_desktopBitmap.Width, _surfaceWidth), Math.Min(_desktopBitmap.Height, _surfaceHeight)),
            ImageLockMode.ReadOnly,
            PixelFormat.Format32bppPArgb);

        try
        {
            int copyW = srcData.Width;
            int copyH = srcData.Height;
            int srcStride = srcData.Stride;
            int dstStride = _surfaceWidth * 4;
            byte* pSrcBase = (byte*)srcData.Scan0;
            byte* pBrightBase = (byte*)_brightBits;
            byte* pDimmedBase = (byte*)_dimmedBits;
            byte* pBackBase = (byte*)_backBufferBits;

            Parallel.For(0, copyH, y =>
            {
                byte* sRow = pSrcBase + (long)y * srcStride;
                byte* bRow = pBrightBase + (long)y * dstStride;
                byte* dRow = pDimmedBase + (long)y * dstStride;
                byte* kRow = pBackBase + (long)y * dstStride;

                int rowBytes = copyW * 4;
                Buffer.MemoryCopy(sRow, bRow, dstStride, rowBytes);

                uint* sPx = (uint*)sRow;
                uint* dPx = (uint*)dRow;
                for (int x = 0; x < copyW; x++)
                {
                    uint px = sPx[x];
                    uint b = ((px & 0xFFu) * 152u + 2000u) >> 8;
                    uint g = (((px >> 8) & 0xFFu) * 152u + 2000u) >> 8;
                    uint r = (((px >> 16) & 0xFFu) * 152u + 2000u) >> 8;
                    dPx[x] = 0xFF000000u | (r << 16) | (g << 8) | b;
                }

                Buffer.MemoryCopy(dRow, kRow, dstStride, rowBytes);
            });
        }
        finally
        {
            _desktopBitmap.UnlockBits(srcData);
        }
    }

    private (IntPtr MemDc, IntPtr Dib, IntPtr OldBmp, IntPtr Bits) CreateSurfaceDib(IntPtr referenceDc)
    {
        IntPtr memDc = CreateCompatibleDC(referenceDc);
        if (memDc == IntPtr.Zero)
        {
            throw new InvalidOperationException("CreateCompatibleDC failed.");
        }

        var bmi = new BITMAPINFOHEADER
        {
            biSize = (uint)Marshal.SizeOf<BITMAPINFOHEADER>(),
            biWidth = _surfaceWidth,
            biHeight = -_surfaceHeight, // Top-down DIB matching GDI BitBlt & pointer row order
            biPlanes = 1,
            biBitCount = 32,
            biCompression = BI_RGB
        };

        IntPtr dib = CreateDIBSection(memDc, ref bmi, DIB_RGB_COLORS, out IntPtr bits, IntPtr.Zero, 0);
        if (dib == IntPtr.Zero || bits == IntPtr.Zero)
        {
            DeleteDC(memDc);
            throw new InvalidOperationException("CreateDIBSection failed.");
        }

        IntPtr oldBmp = SelectObject(memDc, dib);
        return (memDc, dib, oldBmp, bits);
    }

    private void RenderInitialBackBuffer()
    {
        Rectangle currSelection = GetActiveSelectionClient();
        if (!currSelection.IsEmpty)
        {
            BitBlt(
                _backBufferDc,
                currSelection.X,
                currSelection.Y,
                currSelection.Width,
                currSelection.Height,
                _brightMemDc,
                currSelection.X,
                currSelection.Y,
                SRCCOPY);
            DrawSelectionBorders(_backBufferDc, currSelection);
        }

        Rectangle currPill = ComputeDimensionPillRect(currSelection, out string pillText);
        bool showToolbar = !_isDragging;
        if (!currPill.IsEmpty || showToolbar)
        {
            using Graphics g = Graphics.FromHdc(_backBufferDc);
            g.SmoothingMode = SmoothingMode.AntiAlias;
            if (!currPill.IsEmpty)
            {
                DrawDimensionPill(g, currPill, pillText);
            }
            if (showToolbar)
            {
                DrawToolbar(g);
            }
        }

        _paintedSelection = currSelection;
        _paintedPill = currPill;
        _paintedPillText = pillText;
        _paintedToolbar = showToolbar;
        _toolbarDirty = false;
    }

    protected override void WndProc(ref Message m)
    {
        if (m.Msg == WM_ERASEBKGND)
        {
            m.Result = new IntPtr(1);
            return;
        }

        if (m.Msg == WM_DPICHANGED)
        {
            // Prevent WinForms from auto-rescaling multi-monitor spans across monitors with different DPI.
            m.Result = IntPtr.Zero;
            return;
        }

        if (m.Msg == WM_APP_PRESENT)
        {
            Volatile.Write(ref _presentPosted, 0);
            if (Interlocked.Exchange(ref _frameDirty, 0) != 0 && !IsDisposed && !_nativeCleanedUp)
            {
                RenderDirtyFrame(sampleLiveCursor: true);
            }
            m.Result = IntPtr.Zero;
            return;
        }

        base.WndProc(ref m);
    }

    protected override void OnPaintBackground(PaintEventArgs e)
    {
        // Background is fully pre-composited in _backBufferDc.
    }

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        Volatile.Write(ref _overlayHwnd, Handle);
    }

    protected override void OnHandleDestroyed(EventArgs e)
    {
        Interlocked.Exchange(ref _overlayHwnd, IntPtr.Zero);
        base.OnHandleDestroyed(e);
    }

    protected override void OnShown(EventArgs e)
    {
        base.OnShown(e);
        SetWindowPos(
            Handle,
            new IntPtr(-1 /* HWND_TOPMOST */),
            _virtualBounds.Left,
            _virtualBounds.Top,
            _virtualBounds.Width,
            _virtualBounds.Height,
            SWP_SHOWWINDOW);
        Activate();
        SetForegroundWindow(Handle);
        Focus();
        StartPacerThread();
    }

    protected override void OnFormClosed(FormClosedEventArgs e)
    {
        StopPacerThread();
        base.OnFormClosed(e);
    }

    private void StartPacerThread()
    {
        if (_pacerThread is not null)
        {
            return;
        }

        Interlocked.Exchange(ref _pacerStopRequested, 0);
        _pacerThread = new Thread(PacerLoop)
        {
            IsBackground = true,
            Priority = ThreadPriority.AboveNormal,
            Name = "SnipOverlayVSyncPacer"
        };
        _pacerThread.Start();
    }

    private void StopPacerThread()
    {
        Interlocked.Exchange(ref _pacerStopRequested, 1);
        try
        {
            _dirtyWakeEvent.Set();
        }
        catch (ObjectDisposedException)
        {
        }

        if (_pacerThread is { IsAlive: true })
        {
            _pacerThread.Join(250);
        }
    }

    private void RequestVSyncRender()
    {
        Interlocked.Exchange(ref _frameDirty, 1);
        try
        {
            _dirtyWakeEvent.Set();
        }
        catch (ObjectDisposedException)
        {
        }
    }

    private void PacerLoop()
    {
        IntPtr highResTimer = CreateWaitableTimerExW(
            IntPtr.Zero,
            null,
            CREATE_WAITABLE_TIMER_HIGH_RESOLUTION,
            TIMER_ALL_ACCESS);

        bool useDwmFlush = true;
        int dwmAnomalyCount = 0;
        bool wasContinuous = false;
        long lastFlushTicks = 0;
        long nextDeadlineTicks = 0;
        long qpcFreq = Stopwatch.Frequency;
        long trimMarginTicks = (qpcFreq * 35L) / 100000L; // ~0.35 ms spin-trim cushion

        try
        {
            while (Volatile.Read(ref _pacerStopRequested) == 0)
            {
                if (Volatile.Read(ref _frameDirty) == 0)
                {
                    wasContinuous = false;
                    _dirtyWakeEvent.WaitOne(50);
                    continue;
                }

                _dirtyWakeEvent.Reset();
                if (Volatile.Read(ref _pacerStopRequested) != 0)
                {
                    break;
                }

                int hz = Math.Clamp(Volatile.Read(ref _targetRefreshHz), 60, 500);
                long targetPeriodTicks = Math.Max(1L, qpcFreq / hz);

                if (useDwmFlush)
                {
                    int hr = DwmFlush();
                    long now = Stopwatch.GetTimestamp();
                    if (hr != 0)
                    {
                        useDwmFlush = false;
                        nextDeadlineTicks = now + targetPeriodTicks;
                    }
                    else if (wasContinuous)
                    {
                        long flushPeriod = now - lastFlushTicks;
                        if (flushPeriod < targetPeriodTicks / 4 || flushPeriod > (targetPeriodTicks * 14L) / 10L)
                        {
                            dwmAnomalyCount++;
                            if (dwmAnomalyCount >= 3)
                            {
                                useDwmFlush = false;
                                nextDeadlineTicks = now + targetPeriodTicks;
                            }
                        }
                        else
                        {
                            dwmAnomalyCount = 0;
                        }
                    }

                    lastFlushTicks = now;
                    wasContinuous = true;
                }
                else
                {
                    long now = Stopwatch.GetTimestamp();
                    if (!wasContinuous || nextDeadlineTicks <= now)
                    {
                        nextDeadlineTicks = now + targetPeriodTicks;
                    }

                    while (Volatile.Read(ref _pacerStopRequested) == 0)
                    {
                        long remaining = nextDeadlineTicks - Stopwatch.GetTimestamp();
                        if (remaining <= 0)
                        {
                            break;
                        }

                        if (highResTimer != IntPtr.Zero && remaining > trimMarginTicks * 2)
                        {
                            long sleep100Ns = -(((remaining - trimMarginTicks) * 10_000_000L) / qpcFreq);
                            if (sleep100Ns < -1000L &&
                                SetWaitableTimer(highResTimer, in sleep100Ns, 0, IntPtr.Zero, IntPtr.Zero, false))
                            {
                                WaitForSingleObject(highResTimer, INFINITE);
                                continue;
                            }
                        }

                        Thread.SpinWait(16);
                    }

                    nextDeadlineTicks += targetPeriodTicks;
                    long after = Stopwatch.GetTimestamp();
                    if (nextDeadlineTicks < after)
                    {
                        nextDeadlineTicks = after + targetPeriodTicks;
                    }
                    wasContinuous = true;
                }

                if (Volatile.Read(ref _pacerStopRequested) == 0 &&
                    Volatile.Read(ref _frameDirty) != 0 &&
                    Interlocked.CompareExchange(ref _presentPosted, 1, 0) == 0)
                {
                    IntPtr hwnd = Volatile.Read(ref _overlayHwnd);
                    if (hwnd == IntPtr.Zero || !PostMessage(hwnd, WM_APP_PRESENT, IntPtr.Zero, IntPtr.Zero))
                    {
                        Volatile.Write(ref _presentPosted, 0);
                    }
                }
            }
        }
        finally
        {
            if (highResTimer != IntPtr.Zero)
            {
                CloseHandle(highResTimer);
            }
        }
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        if (e.KeyCode == Keys.Escape)
        {
            DialogResult = DialogResult.Cancel;
            Close();
            return;
        }

        switch (e.KeyCode)
        {
            case Keys.R:
                SetMode(SnipMode.Region);
                break;
            case Keys.W:
                SetMode(SnipMode.Window);
                break;
            case Keys.F:
                SetMode(SnipMode.Screen);
                break;
            case Keys.A:
                CompleteSelection(_virtualBounds);
                break;
        }

        base.OnKeyDown(e);
    }

    protected override void OnMouseDown(MouseEventArgs e)
    {
        if (e.Button == MouseButtons.Right)
        {
            if (_isDragging)
            {
                _isDragging = false;
                Interlocked.Exchange(ref _frameDirty, 0);
                RenderDirtyFrame(sampleLiveCursor: false);
            }
            else
            {
                DialogResult = DialogResult.Cancel;
                Close();
            }
            return;
        }

        if (e.Button != MouseButtons.Left)
        {
            return;
        }

        ToolbarButton? hitBtn = HitTestToolbar(e.Location);
        if (hitBtn is not null)
        {
            ExecuteToolbarAction(hitBtn);
            return;
        }

        if (_mode == SnipMode.Region)
        {
            _isDragging = true;
            _dragStartClient = ClampToSurface(e.Location);
            _dragCurrentClient = _dragStartClient;
            int hz = LookupRefreshHz(_dragStartClient);
            _dragStartMonitorHz = hz;
            Volatile.Write(ref _targetRefreshHz, hz);
            Capture = true;
            Interlocked.Exchange(ref _frameDirty, 0);
            RenderDirtyFrame(sampleLiveCursor: false);
        }
        else if (_mode == SnipMode.Window)
        {
            Rectangle target = _hoveredWindowClient;
            if (!target.IsEmpty)
            {
                CompleteSelection(ClientToScreenRect(target));
            }
        }
        else if (_mode == SnipMode.Screen)
        {
            Rectangle target = _hoveredMonitorClient;
            if (!target.IsEmpty)
            {
                CompleteSelection(ClientToScreenRect(target));
            }
        }

        base.OnMouseDown(e);
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        if (_isDragging)
        {
            _dragCurrentClient = ClampToSurface(e.Location);
            int hz = Math.Max(_dragStartMonitorHz, LookupRefreshHz(_dragCurrentClient));
            Volatile.Write(ref _targetRefreshHz, hz);
            RequestVSyncRender();
            return;
        }

        Point pt = ClampToSurface(e.Location);
        Volatile.Write(ref _targetRefreshHz, LookupRefreshHz(pt));

        ToolbarButton? btn = HitTestToolbar(e.Location);
        string? newHoveredId = btn?.Id;
        Cursor = btn is not null ? Cursors.Hand : (_mode == SnipMode.Region ? Cursors.Cross : Cursors.Hand);

        bool btnChanged = !string.Equals(_hoveredButtonId, newHoveredId, StringComparison.Ordinal);
        _hoveredButtonId = newHoveredId;
        if (btnChanged)
        {
            _toolbarDirty = true;
        }

        if (UpdateHoverTargets(pt) || btnChanged)
        {
            RequestVSyncRender();
        }

        base.OnMouseMove(e);
    }

    protected override void OnMouseUp(MouseEventArgs e)
    {
        if (_isDragging && e.Button == MouseButtons.Left)
        {
            _isDragging = false;
            Capture = false;
            Interlocked.Exchange(ref _frameDirty, 0);
            _dragCurrentClient = ClampToSurface(e.Location);
            Rectangle rect = NormalizeRect(_dragStartClient, _dragCurrentClient);
            if (rect.Width >= 3 && rect.Height >= 3)
            {
                CompleteSelection(ClientToScreenRect(rect));
            }
            else
            {
                RenderDirtyFrame(sampleLiveCursor: false);
            }
            return;
        }

        base.OnMouseUp(e);
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        if (_nativeCleanedUp || _backBufferDc == IntPtr.Zero)
        {
            return;
        }

        Rectangle clip = Rectangle.Intersect(e.ClipRectangle, _surfaceBounds);
        if (clip.IsEmpty)
        {
            return;
        }

        IntPtr hdc = e.Graphics.GetHdc();
        try
        {
            BitBlt(hdc, clip.X, clip.Y, clip.Width, clip.Height, _backBufferDc, clip.X, clip.Y, SRCCOPY);
        }
        finally
        {
            e.Graphics.ReleaseHdc(hdc);
        }
    }

    private void RenderDirtyFrame(bool sampleLiveCursor, bool presentToWindow = true)
    {
        if (_nativeCleanedUp || _backBufferDc == IntPtr.Zero)
        {
            return;
        }

        if (sampleLiveCursor && _isDragging && IsHandleCreated)
        {
            _dragCurrentClient = ClampToSurface(PointToClient(Cursor.Position));
            Volatile.Write(ref _targetRefreshHz, Math.Max(_dragStartMonitorHz, LookupRefreshHz(_dragCurrentClient)));
        }

        Rectangle currSelection = GetActiveSelectionClient();
        bool showToolbar = !_isDragging;
        Rectangle currPill = ComputeDimensionPillRect(currSelection, out string pillText);

        bool selectionChanged = currSelection != _paintedSelection;
        bool pillChanged = currPill != _paintedPill || !string.Equals(pillText, _paintedPillText, StringComparison.Ordinal);
        bool toolbarVisibilityChanged = showToolbar != _paintedToolbar;

        if (!selectionChanged && !pillChanged && !toolbarVisibilityChanged && !_toolbarDirty)
        {
            return;
        }

        _dirtyRects.Clear();

        if (toolbarVisibilityChanged || _toolbarDirty)
        {
            AddClampedDirtyRect(Rectangle.Inflate(_toolbarRectClient, 2, 2));
        }

        if (!_paintedPill.IsEmpty && _paintedPill != currPill)
        {
            AddClampedDirtyRect(Rectangle.Inflate(_paintedPill, 2, 2));
        }

        if (!currPill.IsEmpty && (selectionChanged || pillChanged))
        {
            AddClampedDirtyRect(Rectangle.Inflate(currPill, 2, 2));
        }

        if (selectionChanged)
        {
            if (_paintedSelection.IsEmpty)
            {
                AddClampedDirtyRect(Rectangle.Inflate(currSelection, 3, 3));
            }
            else if (currSelection.IsEmpty)
            {
                AddClampedDirtyRect(Rectangle.Inflate(_paintedSelection, 3, 3));
            }
            else
            {
                Rectangle outer = ClampToSurfaceRect(Rectangle.Inflate(Rectangle.Union(_paintedSelection, currSelection), 3, 3));
                Rectangle hole = ComputeSafeUnchangedHole(_paintedSelection, currSelection, outer);

                if (hole.IsEmpty)
                {
                    AddClampedDirtyRect(outer);
                }
                else
                {
                    if (hole.Top > outer.Top)
                    {
                        AddClampedDirtyRect(new Rectangle(outer.Left, outer.Top, outer.Width, hole.Top - outer.Top));
                    }
                    if (outer.Bottom > hole.Bottom)
                    {
                        AddClampedDirtyRect(new Rectangle(outer.Left, hole.Bottom, outer.Width, outer.Bottom - hole.Bottom));
                    }
                    if (hole.Left > outer.Left)
                    {
                        AddClampedDirtyRect(new Rectangle(outer.Left, hole.Top, hole.Left - outer.Left, hole.Height));
                    }
                    if (outer.Right > hole.Right)
                    {
                        AddClampedDirtyRect(new Rectangle(hole.Right, hole.Top, outer.Right - hole.Right, hole.Height));
                    }
                }
            }
        }

        if (_dirtyRects.Count == 0)
        {
            return;
        }

        // Phase 1: Restore dimmed base & reveal bright interior for every dirty rectangle.
        for (int i = 0; i < _dirtyRects.Count; i++)
        {
            Rectangle r = _dirtyRects[i];
            BitBlt(_backBufferDc, r.X, r.Y, r.Width, r.Height, _dimmedMemDc, r.X, r.Y, SRCCOPY);

            if (!currSelection.IsEmpty)
            {
                Rectangle brightHit = Rectangle.Intersect(r, currSelection);
                if (!brightHit.IsEmpty)
                {
                    BitBlt(
                        _backBufferDc,
                        brightHit.X,
                        brightHit.Y,
                        brightHit.Width,
                        brightHit.Height,
                        _brightMemDc,
                        brightHit.X,
                        brightHit.Y,
                        SRCCOPY);
                }
            }
        }

        // Phase 2: Paint crisp 1px dark contrast + 1px white perimeter borders via Win32 FillRect.
        if (!currSelection.IsEmpty)
        {
            DrawSelectionBorders(_backBufferDc, currSelection);
        }

        // Phase 3: Paint pill and/or toolbar only when needed or when touched by a dirty strip.
        bool needPill = !currPill.IsEmpty && (pillChanged || AnyDirtyIntersects(currPill));
        bool needToolbar = showToolbar && (_toolbarDirty || !_paintedToolbar || AnyDirtyIntersects(_toolbarRectClient));

        if (needPill)
        {
            AddClampedDirtyRectIfNeeded(Rectangle.Inflate(currPill, 2, 2));
        }
        if (needToolbar)
        {
            AddClampedDirtyRectIfNeeded(Rectangle.Inflate(_toolbarRectClient, 2, 2));
        }

        if (needPill || needToolbar)
        {
            using Graphics g = Graphics.FromHdc(_backBufferDc);
            g.SmoothingMode = SmoothingMode.AntiAlias;
            if (needPill)
            {
                DrawDimensionPill(g, currPill, pillText);
            }
            if (needToolbar)
            {
                DrawToolbar(g);
            }
        }

        _paintedSelection = currSelection;
        _paintedPill = currPill;
        _paintedPillText = pillText;
        _paintedToolbar = showToolbar;
        _toolbarDirty = false;

        // Phase 4: Present updated regions directly to window HDC without triggering WM_PAINT backbuffer churn.
        if (presentToWindow && IsHandleCreated && Visible)
        {
            IntPtr wndDc = GetDC(Handle);
            if (wndDc != IntPtr.Zero)
            {
                try
                {
                    for (int i = 0; i < _dirtyRects.Count; i++)
                    {
                        Rectangle r = _dirtyRects[i];
                        BitBlt(wndDc, r.X, r.Y, r.Width, r.Height, _backBufferDc, r.X, r.Y, SRCCOPY);
                    }
                    GdiFlush();
                }
                finally
                {
                    ReleaseDC(Handle, wndDc);
                }
            }
        }
    }

    private Rectangle ComputeSafeUnchangedHole(Rectangle oldSel, Rectangle newSel, Rectangle outer)
    {
        if (oldSel.Width <= 6 || oldSel.Height <= 6 || newSel.Width <= 6 || newSel.Height <= 6)
        {
            return Rectangle.Empty;
        }

        Rectangle innerOld = Rectangle.Inflate(oldSel, -3, -3);
        Rectangle innerNew = Rectangle.Inflate(newSel, -3, -3);
        Rectangle hole = Rectangle.Intersect(innerOld, innerNew);
        return hole.IsEmpty ? Rectangle.Empty : Rectangle.Intersect(hole, outer);
    }

    private void AddClampedDirtyRect(Rectangle rect)
    {
        Rectangle clipped = ClampToSurfaceRect(rect);
        if (!clipped.IsEmpty)
        {
            _dirtyRects.Add(clipped);
        }
    }

    private void AddClampedDirtyRectIfNeeded(Rectangle rect)
    {
        Rectangle clipped = ClampToSurfaceRect(rect);
        if (clipped.IsEmpty)
        {
            return;
        }

        for (int i = 0; i < _dirtyRects.Count; i++)
        {
            if (_dirtyRects[i].Contains(clipped))
            {
                return;
            }
        }
        _dirtyRects.Add(clipped);
    }

    private bool AnyDirtyIntersects(Rectangle target)
    {
        for (int i = 0; i < _dirtyRects.Count; i++)
        {
            if (_dirtyRects[i].IntersectsWith(target))
            {
                return true;
            }
        }
        return false;
    }

    private void DrawSelectionBorders(IntPtr hdc, Rectangle sel)
    {
        int x1 = sel.Left;
        int y1 = sel.Top;
        int x2 = sel.Right;
        int y2 = sel.Bottom;

        // Outer 1px dark contrast border (#222222) at [x1-1 .. x2+1) x [y1-1 .. y2+1)
        int ox1 = Math.Max(0, x1 - 1);
        int oy1 = Math.Max(0, y1 - 1);
        int ox2 = Math.Min(_surfaceWidth, x2 + 1);
        int oy2 = Math.Min(_surfaceHeight, y2 + 1);

        if (y1 > 0 && ox1 < ox2)
        {
            var r = new RECT(ox1, y1 - 1, ox2, y1);
            FillRect(hdc, ref r, _outerBorderBrush);
        }
        if (y2 < _surfaceHeight && ox1 < ox2)
        {
            var r = new RECT(ox1, y2, ox2, y2 + 1);
            FillRect(hdc, ref r, _outerBorderBrush);
        }
        if (x1 > 0 && y1 < y2)
        {
            var r = new RECT(x1 - 1, Math.Max(0, y1), x1, Math.Min(_surfaceHeight, y2));
            FillRect(hdc, ref r, _outerBorderBrush);
        }
        if (x2 < _surfaceWidth && y1 < y2)
        {
            var r = new RECT(x2, Math.Max(0, y1), x2 + 1, Math.Min(_surfaceHeight, y2));
            FillRect(hdc, ref r, _outerBorderBrush);
        }

        // Inner 1px crisp white selection perimeter (#FFFFFF) inside [x1 .. x2) x [y1 .. y2)
        int ix1 = Math.Max(0, x1);
        int iy1 = Math.Max(0, y1);
        int ix2 = Math.Min(_surfaceWidth, x2);
        int iy2 = Math.Min(_surfaceHeight, y2);
        if (ix1 >= ix2 || iy1 >= iy2)
        {
            return;
        }

        var topW = new RECT(ix1, iy1, ix2, Math.Min(iy1 + 1, iy2));
        FillRect(hdc, ref topW, _whiteBorderBrush);

        if (iy2 - iy1 > 1)
        {
            var botW = new RECT(ix1, iy2 - 1, ix2, iy2);
            FillRect(hdc, ref botW, _whiteBorderBrush);
        }

        var leftW = new RECT(ix1, iy1, Math.Min(ix1 + 1, ix2), iy2);
        FillRect(hdc, ref leftW, _whiteBorderBrush);

        if (ix2 - ix1 > 1)
        {
            var rightW = new RECT(ix2 - 1, iy1, ix2, iy2);
            FillRect(hdc, ref rightW, _whiteBorderBrush);
        }
    }

    private void SetMode(SnipMode mode)
    {
        _mode = mode;
        _isDragging = false;
        _toolbarDirty = true;
        UpdateHoverTargets(ClampToSurface(PointToClient(Cursor.Position)));
        Cursor = _mode == SnipMode.Region ? Cursors.Cross : Cursors.Hand;
        RenderDirtyFrame(sampleLiveCursor: false);
    }

    private void CompleteSelection(Rectangle screenRect)
    {
        SelectedScreenRegion = Rectangle.Intersect(screenRect, _virtualBounds);
        DialogResult = (SelectedScreenRegion.Width < 1 || SelectedScreenRegion.Height < 1)
            ? DialogResult.Cancel
            : DialogResult.OK;
        Close();
    }

    private void LayoutToolbarForPoint(Point cursorScreen)
    {
        Rectangle monitorScreen = _virtualBounds;
        foreach (var mon in _monitors)
        {
            if (mon.Bounds.Contains(cursorScreen))
            {
                monitorScreen = mon.Bounds;
                break;
            }
        }

        Rectangle monitorClient = ScreenToClientRect(monitorScreen);

        var specs = new (string Id, string Label, SnipMode? Mode)[]
        {
            ("Region", "Region (R)", SnipMode.Region),
            ("Window", "Window (W)", SnipMode.Window),
            ("Screen", "Screen (F)", SnipMode.Screen),
            ("All", "All Screens (A)", null),
            ("Cancel", "✕", null)
        };

        const int padX = 12;
        const int gap = 4;
        const int outerPad = 6;
        const int btnHeight = 28;

        int totalWidth = outerPad * 2;
        var widths = new int[specs.Length];
        for (int i = 0; i < specs.Length; i++)
        {
            Size textSize = TextRenderer.MeasureText(specs[i].Label, _toolbarFont, Size.Empty, TextFormatFlags.NoPadding);
            widths[i] = textSize.Width + padX * 2;
            totalWidth += widths[i];
            if (i < specs.Length - 1) totalWidth += gap;
        }

        int barHeight = btnHeight + outerPad * 2;
        int barX = monitorClient.Left + (monitorClient.Width - totalWidth) / 2;
        int barY = monitorClient.Top + 16;
        _toolbarRectClient = new Rectangle(barX, barY, totalWidth, barHeight);

        _toolbarButtons = new List<ToolbarButton>(specs.Length);
        int curX = barX + outerPad;
        int curY = barY + outerPad;
        for (int i = 0; i < specs.Length; i++)
        {
            var r = new Rectangle(curX, curY, widths[i], btnHeight);
            _toolbarButtons.Add(new ToolbarButton(specs[i].Id, specs[i].Label, r, specs[i].Mode));
            curX += widths[i] + gap;
        }
        _toolbarDirty = true;
    }

    private ToolbarButton? HitTestToolbar(Point clientPoint)
    {
        if (_isDragging || !_toolbarRectClient.Contains(clientPoint))
        {
            return null;
        }

        foreach (var btn in _toolbarButtons)
        {
            if (btn.Bounds.Contains(clientPoint))
            {
                return btn;
            }
        }

        return null;
    }

    private void ExecuteToolbarAction(ToolbarButton btn)
    {
        if (btn.Mode.HasValue)
        {
            SetMode(btn.Mode.Value);
            return;
        }

        if (btn.Id == "All")
        {
            CompleteSelection(_virtualBounds);
            return;
        }

        if (btn.Id == "Cancel")
        {
            DialogResult = DialogResult.Cancel;
            Close();
        }
    }

    private bool UpdateHoverTargets(Point clientPoint)
    {
        Point screenPt = new(clientPoint.X + _virtualBounds.Left, clientPoint.Y + _virtualBounds.Top);

        Rectangle newMon = Rectangle.Empty;
        foreach (var mon in _monitors)
        {
            if (mon.Bounds.Contains(screenPt))
            {
                newMon = ScreenToClientRect(mon.Bounds);
                break;
            }
        }

        Rectangle newWin = Rectangle.Empty;
        if (_mode == SnipMode.Window && !_toolbarRectClient.Contains(clientPoint))
        {
            foreach (Rectangle win in _windowBounds)
            {
                if (win.Contains(screenPt))
                {
                    Rectangle clipped = Rectangle.Intersect(win, _virtualBounds);
                    if (!clipped.IsEmpty)
                    {
                        newWin = ScreenToClientRect(clipped);
                        break;
                    }
                }
            }
        }

        bool changed = newMon != _hoveredMonitorClient || newWin != _hoveredWindowClient;
        _hoveredMonitorClient = newMon;
        _hoveredWindowClient = newWin;
        return changed;
    }

    private Rectangle GetActiveSelectionClient()
    {
        Rectangle rect = _isDragging
            ? NormalizeRect(_dragStartClient, _dragCurrentClient)
            : _mode switch
            {
                SnipMode.Window => _hoveredWindowClient,
                SnipMode.Screen => _hoveredMonitorClient,
                _ => Rectangle.Empty
            };

        return (rect.Width > 0 && rect.Height > 0) ? rect : Rectangle.Empty;
    }

    private Rectangle ComputeDimensionPillRect(Rectangle selection, out string text)
    {
        if (selection.Width <= 0 || selection.Height <= 0)
        {
            text = string.Empty;
            return Rectangle.Empty;
        }

        text = $"{selection.Width} × {selection.Height} px";
        Size textSize = TextRenderer.MeasureText(text, _dimFont, Size.Empty, TextFormatFlags.NoPadding);
        int pw = textSize.Width + 14;
        int ph = textSize.Height + 8;

        int px = selection.X;
        int py = selection.Y - ph - 6;
        if (py < 4)
        {
            py = selection.Y + 6;
        }
        if (px + pw > _surfaceWidth - 4)
        {
            px = Math.Max(4, _surfaceWidth - pw - 4);
        }

        return new Rectangle(px, py, pw, ph);
    }

    private void DrawDimensionPill(Graphics g, Rectangle pillRect, string text)
    {
        using GraphicsPath path = CreateRoundedRect(pillRect, 6);
        using var bg = new SolidBrush(Color.FromArgb(236, 28, 28, 28));
        using var border = new Pen(Color.FromArgb(95, 255, 255, 255), 1f);
        g.FillPath(bg, path);
        g.DrawPath(border, path);

        TextRenderer.DrawText(
            g,
            text,
            _dimFont,
            pillRect,
            Color.White,
            TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding);
    }

    private void DrawToolbar(Graphics g)
    {
        using GraphicsPath barPath = CreateRoundedRect(_toolbarRectClient, 10);
        using var barBg = new SolidBrush(Color.FromArgb(240, 28, 28, 28));
        using var barBorder = new Pen(Color.FromArgb(72, 255, 255, 255), 1f);
        g.FillPath(barBg, barPath);
        g.DrawPath(barBorder, barPath);

        foreach (var btn in _toolbarButtons)
        {
            bool isActive = btn.Mode.HasValue && btn.Mode.Value == _mode;
            bool isHovered = string.Equals(btn.Id, _hoveredButtonId, StringComparison.Ordinal);

            if (isActive || isHovered)
            {
                Color fillColor = isActive
                    ? Color.FromArgb(56, 255, 255, 255)
                    : Color.FromArgb(32, 255, 255, 255);
                using GraphicsPath btnPath = CreateRoundedRect(btn.Bounds, 7);
                using var btnBg = new SolidBrush(fillColor);
                g.FillPath(btnBg, btnPath);

                if (isActive)
                {
                    using var activePen = new Pen(Color.FromArgb(145, 255, 255, 255), 1f);
                    g.DrawPath(activePen, btnPath);
                }
            }

            Color textColor = (isActive || isHovered)
                ? Color.White
                : Color.FromArgb(220, 220, 220);
            TextRenderer.DrawText(
                g,
                btn.Label,
                _toolbarFont,
                btn.Bounds,
                textColor,
                TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding);
        }
    }

    private static GraphicsPath CreateRoundedRect(Rectangle bounds, int radius)
    {
        int d = radius * 2;
        var path = new GraphicsPath();
        path.AddArc(bounds.X, bounds.Y, d, d, 180, 90);
        path.AddArc(bounds.Right - d, bounds.Y, d, d, 270, 90);
        path.AddArc(bounds.Right - d, bounds.Bottom - d, d, d, 0, 90);
        path.AddArc(bounds.X, bounds.Bottom - d, d, d, 90, 90);
        path.CloseFigure();
        return path;
    }

    private Point ClampToSurface(Point p) =>
        new(Math.Clamp(p.X, 0, _surfaceWidth), Math.Clamp(p.Y, 0, _surfaceHeight));

    private Rectangle ClampToSurfaceRect(Rectangle r) =>
        Rectangle.Intersect(r, _surfaceBounds);

    private static Rectangle NormalizeRect(Point a, Point b)
    {
        int x1 = Math.Min(a.X, b.X);
        int y1 = Math.Min(a.Y, b.Y);
        int x2 = Math.Max(a.X, b.X);
        int y2 = Math.Max(a.Y, b.Y);
        return new Rectangle(x1, y1, x2 - x1, y2 - y1);
    }

    private Rectangle ScreenToClientRect(Rectangle r) =>
        new(r.Left - _virtualBounds.Left, r.Top - _virtualBounds.Top, r.Width, r.Height);

    private Rectangle ClientToScreenRect(Rectangle r) =>
        new(r.Left + _virtualBounds.Left, r.Top + _virtualBounds.Top, r.Width, r.Height);

    private unsafe Color ReadBackBufferPixel(int x, int y)
    {
        if ((uint)x >= (uint)_surfaceWidth || (uint)y >= (uint)_surfaceHeight)
        {
            throw new ArgumentOutOfRangeException(
                nameof(x),
                $"Pixel ({x},{y}) out of range for {_surfaceWidth}x{_surfaceHeight} surface.");
        }

        uint px = *((uint*)_backBufferBits + (long)y * _surfaceWidth + x);
        byte b = (byte)(px & 0xFFu);
        byte g = (byte)((px >> 8) & 0xFFu);
        byte r = (byte)((px >> 16) & 0xFFu);
        return Color.FromArgb(255, r, g, b);
    }

    /// <summary>
    /// Headless benchmark used by --self-test to verify neutral-gray dimming accuracy, zero drag ghosting,
    /// and 240+ Hz incremental dirty-rect frame times on a 5120x1440 dual-monitor canvas.
    /// </summary>
    public static unsafe OverlayBenchmarkResult RunDragBenchmark(int width = 5120, int height = 1440, int frameCount = 240)
    {
        using var bmp = new Bitmap(width, height, PixelFormat.Format32bppPArgb);
        BitmapData data = bmp.LockBits(new Rectangle(0, 0, width, height), ImageLockMode.WriteOnly, PixelFormat.Format32bppPArgb);
        try
        {
            uint* basePtr = (uint*)data.Scan0;
            int stridePx = data.Stride / 4;
            Parallel.For(0, height, y =>
            {
                uint* row = basePtr + (long)y * stridePx;
                uint color = y switch
                {
                    >= 10 and < 12 => 0xFF808080u, // Sample neutral mid-gray strip (128,128,128)
                    >= 12 and < 14 => 0xFF000000u, // Sample pure black strip (0,0,0)
                    _ => 0xFFFFFFFFu               // Pure white (255,255,255)
                };
                new Span<uint>(row, width).Fill(color);
            });
        }
        finally
        {
            bmp.UnlockBits(data);
        }

        var vBounds = new Rectangle(0, 0, width, height);
        IReadOnlyList<CapturedMonitorInfo> monitors = [];
        IReadOnlyList<Rectangle> windows = [];

        var setupSw = Stopwatch.StartNew();
        using var form = new SnipOverlayForm(bmp, vBounds, monitors, windows);
        setupSw.Stop();
        double setupMs = setupSw.Elapsed.TotalMilliseconds;

        int sx = Math.Min(100, Math.Max(4, width / 8));
        int sy = Math.Min(100, Math.Max(4, height / 8));
        int bx = Math.Min(900, Math.Max(sx + 20, (width * 3) / 8));
        int by = Math.Min(600, Math.Max(sy + 20, (height * 5) / 12));
        int baseW = bx - sx;
        int baseH = by - sy;
        int peakExtraW = Math.Min(1200, Math.Max(12, width - bx - 16));
        int peakExtraH = Math.Min(600, Math.Max(12, height - by - 16));

        form._isDragging = true;
        form._dragStartClient = new Point(sx, sy);
        form._dragCurrentClient = new Point(sx + 20, sy + 20);
        form.RenderDirtyFrame(sampleLiveCursor: false, presentToWindow: false);

        int half = Math.Max(1, frameCount / 2);
        var dragSw = Stopwatch.StartNew();
        for (int i = 0; i < frameCount; i++)
        {
            double t = i < half
                ? (double)(i + 1) / half
                : 1.0 - (double)(i - half + 1) / Math.Max(1, frameCount - half);

            int curW = (int)Math.Round(baseW + t * peakExtraW);
            int curH = (int)Math.Round(baseH + t * peakExtraH);
            form._dragCurrentClient = new Point(sx + curW, sy + curH);
            form.RenderDirtyFrame(sampleLiveCursor: false, presentToWindow: false);
        }
        dragSw.Stop();

        int midY = (sy + by) / 2;
        Color interior = form.ReadBackBufferPixel((sx + bx) / 2, midY);
        Color restoredOutside = form.ReadBackBufferPixel(bx + (peakExtraW * 5) / 12, by + peakExtraH / 3);
        Color border = form.ReadBackBufferPixel(sx, midY);
        Color outerBorder = form.ReadBackBufferPixel(Math.Max(0, sx - 1), midY);

        return new OverlayBenchmarkResult(
            setupMs,
            dragSw.Elapsed.TotalMilliseconds / frameCount,
            interior,
            restoredOutside,
            border,
            outerBorder);
    }

    private void ReleaseNativeResources()
    {
        if (_nativeCleanedUp)
        {
            return;
        }
        _nativeCleanedUp = true;

        ReleaseSurface(ref _brightMemDc, ref _brightDib, ref _brightOldBmp, ref _brightBits);
        ReleaseSurface(ref _dimmedMemDc, ref _dimmedDib, ref _dimmedOldBmp, ref _dimmedBits);
        ReleaseSurface(ref _backBufferDc, ref _backBufferDib, ref _backBufferOldBmp, ref _backBufferBits);

        if (_outerBorderBrush != IntPtr.Zero)
        {
            DeleteObject(_outerBorderBrush);
            _outerBorderBrush = IntPtr.Zero;
        }
        if (_whiteBorderBrush != IntPtr.Zero)
        {
            DeleteObject(_whiteBorderBrush);
            _whiteBorderBrush = IntPtr.Zero;
        }
    }

    private static void ReleaseSurface(ref IntPtr memDc, ref IntPtr dib, ref IntPtr oldBmp, ref IntPtr bits)
    {
        if (memDc != IntPtr.Zero)
        {
            if (oldBmp != IntPtr.Zero)
            {
                SelectObject(memDc, oldBmp);
                oldBmp = IntPtr.Zero;
            }
            if (dib != IntPtr.Zero)
            {
                DeleteObject(dib);
                dib = IntPtr.Zero;
            }
            DeleteDC(memDc);
            memDc = IntPtr.Zero;
        }
        else if (dib != IntPtr.Zero)
        {
            DeleteObject(dib);
            dib = IntPtr.Zero;
        }
        bits = IntPtr.Zero;
    }

    protected override void Dispose(bool disposing)
    {
        StopPacerThread();
        ReleaseNativeResources();

        if (disposing)
        {
            _toolbarFont.Dispose();
            _dimFont.Dispose();
            if (_pacerThread is null || !_pacerThread.IsAlive)
            {
                _dirtyWakeEvent.Dispose();
            }
        }

        base.Dispose(disposing);
    }
}
