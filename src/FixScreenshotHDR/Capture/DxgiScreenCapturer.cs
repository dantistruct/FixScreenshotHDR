using System.Drawing;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using FixScreenshotHDR.Config;
using FixScreenshotHDR.Display;
using FixScreenshotHDR.Imaging;
using ColorMode = FixScreenshotHDR.Config.ColorMode;

namespace FixScreenshotHDR.Capture;

public sealed record CapturedMonitorInfo(
    string DeviceName,
    string FriendlyName,
    Rectangle Bounds,
    bool AdvancedColorEnabled,
    float WhiteScale,
    float SdrWhiteNits,
    uint CapturedFormat,
    int ColorSpace,
    int BitsPerColor,
    float MaxLuminance,
    bool UsedGdiFallback);

public sealed class CaptureResult : IDisposable
{
    public required Bitmap Canvas { get; init; }
    public required Rectangle VirtualBounds { get; init; }
    public required IReadOnlyList<CapturedMonitorInfo> Monitors { get; init; }
    public required double CaptureMilliseconds { get; init; }

    public void Dispose()
    {
        Canvas.Dispose();
    }
}

public sealed class DxgiScreenCapturer : IDisposable
{
    private const int S_OK = 0;
    private const uint DXGI_ERROR_WAIT_TIMEOUT = 0x887A0027;
    private const uint DXGI_ERROR_ACCESS_LOST = 0x887A0026;
    private const uint DXGI_ERROR_DEVICE_REMOVED = 0x887A0005;
    private const uint DXGI_ERROR_DEVICE_RESET = 0x887A0007;

    private const uint D3D11_SDK_VERSION = 7;
    private const uint D3D11_CREATE_DEVICE_BGRA_SUPPORT = 0x20;
    private const int D3D_DRIVER_TYPE_UNKNOWN = 0;
    private const int D3D_DRIVER_TYPE_HARDWARE = 1;
    private const uint D3D11_USAGE_STAGING = 3;
    private const uint D3D11_CPU_ACCESS_READ = 0x20000;
    private const int D3D11_MAP_READ = 1;

    private static readonly IntPtr DpiAwarenessPerMonitorV2 = new(-4);

    private static readonly Guid IidDxgiFactory1 = new("770aae78-f26f-4dba-a829-253c83d1b387");
    private static readonly Guid IidDxgiAdapter1 = new("29038f61-3839-4626-91fd-086879011a05");
    private static readonly Guid IidDxgiOutput1 = new("00cddea8-939b-4b83-a340-a685226666cc");
    private static readonly Guid IidDxgiOutput5 = new("80A07424-AB52-42EB-833C-0C42FD282D98");
    private static readonly Guid IidDxgiOutput6 = new("068346e8-aaec-4b84-add7-137f513f77a1");
    private static readonly Guid IidD3D11Texture2D = new("6f15aaf2-d208-4e89-9ab4-489535d34f9c");

    private static readonly uint[] PreferredFormats =
    [
        10, // DXGI_FORMAT_R16G16B16A16_FLOAT
        24, // DXGI_FORMAT_R10G10B10A2_UNORM
        87, // DXGI_FORMAT_B8G8R8A8_UNORM
        28  // DXGI_FORMAT_R8G8B8A8_UNORM
    ];

    private sealed class CachedDevice
    {
        public IntPtr Device;
        public IntPtr Context;
    }

    private readonly Dictionary<long, CachedDevice> _deviceCache = new();
    private DwmPokeWindow? _pokeWindow;
    private bool _disposed;

    #region Native Structs & P/Invokes

    [StructLayout(LayoutKind.Sequential)]
    private struct LUID
    {
        public uint LowPart;
        public int HighPart;
        public long AsInt64 => ((long)HighPart << 32) | LowPart;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct DXGI_ADAPTER_DESC1
    {
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)]
        public string Description;
        public uint VendorId;
        public uint DeviceId;
        public uint SubSysId;
        public uint Revision;
        public UIntPtr DedicatedVideoMemory;
        public UIntPtr DedicatedSystemMemory;
        public UIntPtr SharedSystemMemory;
        public LUID AdapterLuid;
        public uint Flags;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct RECT
    {
        public int Left;
        public int Top;
        public int Right;
        public int Bottom;
        public Rectangle ToRectangle() => Rectangle.FromLTRB(Left, Top, Right, Bottom);
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct DXGI_OUTPUT_DESC1
    {
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)]
        public string DeviceName;
        public RECT DesktopCoordinates;
        public int AttachedToDesktop;
        public int Rotation;
        public IntPtr Monitor;
        public uint BitsPerColor;
        public int ColorSpace;
        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 2)]
        public float[] RedPrimary;
        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 2)]
        public float[] GreenPrimary;
        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 2)]
        public float[] BluePrimary;
        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 2)]
        public float[] WhitePoint;
        public float MinLuminance;
        public float MaxLuminance;
        public float MaxFullFrameLuminance;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct DXGI_OUTDUPL_FRAME_INFO
    {
        public long LastPresentTime;
        public long LastMouseUpdateTime;
        public uint AccumulatedFrames;
        public int RectsCoalesced;
        public int ProtectedContentMaskedOut;
        public long PointerPosition;
        public int PointerVisible;
        public uint TotalMetadataBufferSize;
        public uint PointerShapeBufferSize;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct D3D11_TEXTURE2D_DESC
    {
        public uint Width;
        public uint Height;
        public uint MipLevels;
        public uint ArraySize;
        public uint Format;
        public uint SampleCount;
        public uint SampleQuality;
        public uint Usage;
        public uint BindFlags;
        public uint CpuAccessFlags;
        public uint MiscFlags;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct D3D11_SUBRESOURCE_DATA
    {
        public IntPtr pSysMem;
        public uint SysMemPitch;
        public uint SysMemSlicePitch;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct D3D11_MAPPED_SUBRESOURCE
    {
        public IntPtr pData;
        public uint RowPitch;
        public uint DepthPitch;
    }

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate int QueryInterfaceDelegate(IntPtr thisPtr, ref Guid riid, out IntPtr ppvObject);

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate int EnumAdapters1Delegate(IntPtr thisPtr, uint index, out IntPtr ppAdapter);

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate int GetAdapterDesc1Delegate(IntPtr thisPtr, out DXGI_ADAPTER_DESC1 pDesc);

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate int EnumOutputsDelegate(IntPtr thisPtr, uint index, out IntPtr ppOutput);

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate int DuplicateOutputDelegate(IntPtr thisPtr, IntPtr pDevice, out IntPtr ppOutputDuplication);

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate int DuplicateOutput1Delegate(
        IntPtr thisPtr,
        IntPtr pDevice,
        uint flags,
        uint supportedFormatsCount,
        uint[] pSupportedFormats,
        out IntPtr ppOutputDuplication);

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate int GetOutputDesc1Delegate(IntPtr thisPtr, out DXGI_OUTPUT_DESC1 pDesc);

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate int AcquireNextFrameDelegate(
        IntPtr thisPtr,
        uint timeoutInMilliseconds,
        out DXGI_OUTDUPL_FRAME_INFO pFrameInfo,
        out IntPtr ppDesktopResource);

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate int ReleaseFrameDelegate(IntPtr thisPtr);

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate int CreateTexture2DDelegate(
        IntPtr device,
        ref D3D11_TEXTURE2D_DESC pDesc,
        IntPtr pInitialData,
        out IntPtr ppTexture2D);

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate void GetTextureDescDelegate(IntPtr texture, out D3D11_TEXTURE2D_DESC pDesc);

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate void CopyResourceDelegate(IntPtr context, IntPtr pDstResource, IntPtr pSrcResource);

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate int MapDelegate(
        IntPtr context,
        IntPtr pResource,
        uint subresource,
        int mapType,
        uint mapFlags,
        out D3D11_MAPPED_SUBRESOURCE pMappedResource);

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate void UnmapDelegate(IntPtr context, IntPtr pResource, uint subresource);

    private delegate bool EnumWindowsProc(IntPtr hWnd, IntPtr lParam);

    [DllImport("dxgi.dll")]
    private static extern int CreateDXGIFactory1(ref Guid riid, out IntPtr ppFactory);

    [DllImport("d3d11.dll")]
    private static extern int D3D11CreateDevice(
        IntPtr pAdapter,
        int driverType,
        IntPtr software,
        uint flags,
        IntPtr pFeatureLevels,
        uint featureLevels,
        uint sdkVersion,
        out IntPtr ppDevice,
        out int pFeatureLevel,
        out IntPtr ppImmediateContext);

    [DllImport("user32.dll")]
    private static extern IntPtr SetThreadDpiAwarenessContext(IntPtr dpiContext);

    [DllImport("dwmapi.dll")]
    private static extern int DwmFlush();

    [DllImport("user32.dll")]
    private static extern bool EnumWindows(EnumWindowsProc lpEnumFunc, IntPtr lParam);

    [DllImport("user32.dll")]
    private static extern bool IsWindowVisible(IntPtr hWnd);

    [DllImport("user32.dll")]
    private static extern bool IsIconic(IntPtr hWnd);

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint lpdwProcessId);

    [DllImport("user32.dll")]
    private static extern bool GetWindowRect(IntPtr hWnd, out RECT lpRect);

    [DllImport("dwmapi.dll")]
    private static extern int DwmGetWindowAttribute(IntPtr hwnd, int dwAttribute, out RECT pvAttribute, int cbAttribute);

    [DllImport("dwmapi.dll")]
    private static extern int DwmGetWindowAttribute(IntPtr hwnd, int dwAttribute, out int pvAttribute, int cbAttribute);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool SetWindowPos(IntPtr hWnd, IntPtr hWndInsertAfter, int x, int y, int cx, int cy, uint uFlags);

    [DllImport("user32.dll")]
    private static extern bool ShowWindow(IntPtr hWnd, int nCmdShow);

    [DllImport("user32.dll")]
    private static extern bool SetLayeredWindowAttributes(IntPtr hwnd, uint crKey, byte bAlpha, uint dwFlags);

    #endregion

    private sealed class DwmPokeWindow : Form
    {
        private byte _alpha = 1;

        public DwmPokeWindow()
        {
            FormBorderStyle = FormBorderStyle.None;
            StartPosition = FormStartPosition.Manual;
            ShowInTaskbar = false;
            TopMost = true;
            Size = new Size(1, 1);
            BackColor = Color.Black;
        }

        protected override bool ShowWithoutActivation => true;

        protected override CreateParams CreateParams
        {
            get
            {
                const int WS_EX_TOOLWINDOW = 0x00000080;
                const int WS_EX_TRANSPARENT = 0x00000020;
                const int WS_EX_NOACTIVATE = 0x08000000;
                const int WS_EX_LAYERED = 0x00080000;
                CreateParams cp = base.CreateParams;
                cp.ExStyle |= WS_EX_TOOLWINDOW | WS_EX_TRANSPARENT | WS_EX_NOACTIVATE | WS_EX_LAYERED;
                return cp;
            }
        }

        public void Poke(Rectangle outputBounds)
        {
            const uint SWP_NOACTIVATE = 0x0010;
            const uint SWP_SHOWWINDOW = 0x0040;
            const uint LWA_ALPHA = 0x00000002;

            if (!IsHandleCreated)
            {
                CreateHandle();
            }

            _alpha = _alpha == 1 ? (byte)2 : (byte)1;
            SetWindowPos(Handle, new IntPtr(-1), outputBounds.Left, outputBounds.Top, 1, 1, SWP_NOACTIVATE | SWP_SHOWWINDOW);
            SetLayeredWindowAttributes(Handle, 0, _alpha, LWA_ALPHA);
            DwmFlush();
        }

        public void HideQuietly()
        {
            if (IsHandleCreated)
            {
                ShowWindow(Handle, 0 /*SW_HIDE*/);
            }
        }
    }

    /// <summary>
    /// Returns live DXGI output metadata paired with Win32 CCD white-level telemetry.
    /// </summary>
    public static List<CapturedMonitorInfo> ProbeMonitors()
    {
        IntPtr prevDpi = SetThreadDpiAwarenessContext(DpiAwarenessPerMonitorV2);
        try
        {
            var ccdMap = DisplayColorInfo.QueryActiveDisplays();
            var list = new List<CapturedMonitorInfo>();

            Guid iidFactory = IidDxgiFactory1;
            if (CreateDXGIFactory1(ref iidFactory, out IntPtr factory) != S_OK)
            {
                return list;
            }

            try
            {
                var enumAdapters1 = GetVtbl<EnumAdapters1Delegate>(factory, 12);
                for (uint a = 0; enumAdapters1(factory, a, out IntPtr adapter) == S_OK; a++)
                {
                    try
                    {
                        var enumOutputs = GetVtbl<EnumOutputsDelegate>(adapter, 7);
                        for (uint o = 0; enumOutputs(adapter, o, out IntPtr output) == S_OK; o++)
                        {
                            try
                            {
                                var qiOut = GetVtbl<QueryInterfaceDelegate>(output, 0);
                                Guid iidOut6 = IidDxgiOutput6;
                                if (qiOut(output, ref iidOut6, out IntPtr output6) == S_OK)
                                {
                                    try
                                    {
                                        var getDesc1 = GetVtbl<GetOutputDesc1Delegate>(output6, 27);
                                        if (getDesc1(output6, out DXGI_OUTPUT_DESC1 desc) == S_OK && desc.AttachedToDesktop != 0)
                                        {
                                            ccdMap.TryGetValue(desc.DeviceName, out DisplayColorRecord? ccd);
                                            bool hdr = ccd?.AdvancedColorEnabled ?? (desc.ColorSpace == 12);
                                            float scale = ccd?.WhiteScale ?? 1.0f;
                                            float nits = ccd?.SdrWhiteNits ?? 80.0f;
                                            string friendly = ccd?.FriendlyName ?? desc.DeviceName;

                                            list.Add(new CapturedMonitorInfo(
                                                desc.DeviceName,
                                                friendly,
                                                desc.DesktopCoordinates.ToRectangle(),
                                                hdr,
                                                scale,
                                                nits,
                                                0,
                                                desc.ColorSpace,
                                                (int)desc.BitsPerColor,
                                                desc.MaxLuminance,
                                                UsedGdiFallback: false));
                                        }
                                    }
                                    finally
                                    {
                                        Marshal.Release(output6);
                                    }
                                }
                            }
                            finally
                            {
                                Marshal.Release(output);
                            }
                        }
                    }
                    finally
                    {
                        Marshal.Release(adapter);
                    }
                }
            }
            finally
            {
                Marshal.Release(factory);
            }

            return list;
        }
        finally
        {
            if (prevDpi != IntPtr.Zero)
            {
                SetThreadDpiAwarenessContext(prevDpi);
            }
        }
    }

    /// <summary>
    /// Captures all visible non-cloaked top-level window bounds in Z-order (screen coordinates).
    /// </summary>
    public static List<Rectangle> CaptureWindowBoundsSnapshot()
    {
        IntPtr prevDpi = SetThreadDpiAwarenessContext(DpiAwarenessPerMonitorV2);
        try
        {
            uint currentPid = (uint)Environment.ProcessId;
            var results = new List<Rectangle>(64);

            EnumWindows((hWnd, _) =>
            {
                if (!IsWindowVisible(hWnd) || IsIconic(hWnd))
                {
                    return true;
                }

                GetWindowThreadProcessId(hWnd, out uint pid);
                if (pid == currentPid)
                {
                    return true;
                }

                const int DWMWA_EXTENDED_FRAME_BOUNDS = 9;
                const int DWMWA_CLOAKED = 14;

                if (DwmGetWindowAttribute(hWnd, DWMWA_CLOAKED, out int cloaked, sizeof(int)) == S_OK && cloaked != 0)
                {
                    return true;
                }

                RECT r;
                if (DwmGetWindowAttribute(hWnd, DWMWA_EXTENDED_FRAME_BOUNDS, out r, Marshal.SizeOf<RECT>()) != S_OK)
                {
                    if (!GetWindowRect(hWnd, out r))
                    {
                        return true;
                    }
                }

                Rectangle rect = r.ToRectangle();
                if (rect.Width >= 8 && rect.Height >= 8)
                {
                    results.Add(rect);
                }

                return true;
            }, IntPtr.Zero);

            return results;
        }
        finally
        {
            if (prevDpi != IntPtr.Zero)
            {
                SetThreadDpiAwarenessContext(prevDpi);
            }
        }
    }

    /// <summary>
    /// Captures the entire virtual desktop into an SDR-normalized 32bpp bitmap using on-demand DXGI Desktop Duplication.
    /// </summary>
    public CaptureResult CaptureVirtualDesktop(ColorMode colorMode)
    {
        var sw = System.Diagnostics.Stopwatch.StartNew();
        IntPtr prevDpi = SetThreadDpiAwarenessContext(DpiAwarenessPerMonitorV2);

        try
        {
            var ccdMap = DisplayColorInfo.QueryActiveDisplays();
            var outputTargets = new List<(IntPtr Adapter, long AdapterLuid, IntPtr Output, DXGI_OUTPUT_DESC1 Desc)>();

            Guid iidFactory = IidDxgiFactory1;
            int hrFactory = CreateDXGIFactory1(ref iidFactory, out IntPtr factory);
            if (hrFactory != S_OK)
            {
                throw new InvalidOperationException($"CreateDXGIFactory1 failed: 0x{hrFactory:X8}");
            }

            try
            {
                var enumAdapters1 = GetVtbl<EnumAdapters1Delegate>(factory, 12);
                for (uint a = 0; enumAdapters1(factory, a, out IntPtr adapter) == S_OK; a++)
                {
                    Guid iidAdapter1 = IidDxgiAdapter1;
                    var qiAdapter = GetVtbl<QueryInterfaceDelegate>(adapter, 0);
                    long luid = a;
                    if (qiAdapter(adapter, ref iidAdapter1, out IntPtr adapter1) == S_OK)
                    {
                        var getAdapterDesc = GetVtbl<GetAdapterDesc1Delegate>(adapter1, 10);
                        if (getAdapterDesc(adapter1, out DXGI_ADAPTER_DESC1 ad) == S_OK)
                        {
                            luid = ad.AdapterLuid.AsInt64;
                        }
                        Marshal.Release(adapter1);
                    }

                    bool keepAdapter = false;
                    var enumOutputs = GetVtbl<EnumOutputsDelegate>(adapter, 7);
                    for (uint o = 0; enumOutputs(adapter, o, out IntPtr output) == S_OK; o++)
                    {
                        var qiOut = GetVtbl<QueryInterfaceDelegate>(output, 0);
                        Guid iidOut6 = IidDxgiOutput6;
                        if (qiOut(output, ref iidOut6, out IntPtr output6) == S_OK)
                        {
                            var getDesc1 = GetVtbl<GetOutputDesc1Delegate>(output6, 27);
                            if (getDesc1(output6, out DXGI_OUTPUT_DESC1 desc) == S_OK && desc.AttachedToDesktop != 0)
                            {
                                Marshal.AddRef(adapter);
                                outputTargets.Add((adapter, luid, output, desc));
                                keepAdapter = true;
                            }
                            else
                            {
                                Marshal.Release(output);
                            }
                            Marshal.Release(output6);
                        }
                        else
                        {
                            Marshal.Release(output);
                        }
                    }

                    if (!keepAdapter)
                    {
                        Marshal.Release(adapter);
                    }
                    else
                    {
                        Marshal.Release(adapter);
                    }
                }
            }
            finally
            {
                Marshal.Release(factory);
            }

            if (outputTargets.Count == 0)
            {
                throw new InvalidOperationException("No active desktop outputs found.");
            }

            Rectangle virtualBounds = Rectangle.Empty;
            foreach (var t in outputTargets)
            {
                Rectangle r = t.Desc.DesktopCoordinates.ToRectangle();
                virtualBounds = virtualBounds.IsEmpty ? r : Rectangle.Union(virtualBounds, r);
            }

            var canvas = new Bitmap(virtualBounds.Width, virtualBounds.Height, PixelFormat.Format32bppPArgb);
            var monitorInfos = new List<CapturedMonitorInfo>(outputTargets.Count);

            try
            {
                var canvasRect = new Rectangle(0, 0, virtualBounds.Width, virtualBounds.Height);
                BitmapData bmpData = canvas.LockBits(canvasRect, ImageLockMode.WriteOnly, PixelFormat.Format32bppPArgb);

                try
                {
                    foreach (var target in outputTargets)
                    {
                        Rectangle monRect = target.Desc.DesktopCoordinates.ToRectangle();
                        ccdMap.TryGetValue(target.Desc.DeviceName, out DisplayColorRecord? ccd);
                        bool hdrEnabled = ccd?.AdvancedColorEnabled ?? (target.Desc.ColorSpace == 12);
                        float whiteScale = ccd?.WhiteScale ?? 1.0f;
                        float whiteNits = ccd?.SdrWhiteNits ?? 80.0f;
                        string friendly = ccd?.FriendlyName ?? target.Desc.DeviceName;

                        int dstX = monRect.Left - virtualBounds.Left;
                        int dstY = monRect.Top - virtualBounds.Top;

                        bool capturedDxgi = TryCaptureOutputDxgi(
                            target.Adapter,
                            target.AdapterLuid,
                            target.Output,
                            target.Desc,
                            whiteScale,
                            colorMode,
                            bmpData.Scan0,
                            bmpData.Stride,
                            dstX,
                            dstY,
                            monRect.Width,
                            monRect.Height,
                            out uint capturedFormat);

                        if (capturedDxgi)
                        {
                            monitorInfos.Add(new CapturedMonitorInfo(
                                target.Desc.DeviceName,
                                friendly,
                                monRect,
                                hdrEnabled,
                                whiteScale,
                                whiteNits,
                                capturedFormat,
                                target.Desc.ColorSpace,
                                (int)target.Desc.BitsPerColor,
                                target.Desc.MaxLuminance,
                                UsedGdiFallback: false));
                        }
                        else
                        {
                            // Fallback to GDI BitBlt if DXGI duplication is blocked on a virtual/USB display.
                            CopyOutputViaGdiFallback(monRect, bmpData.Scan0, bmpData.Stride, dstX, dstY);
                            monitorInfos.Add(new CapturedMonitorInfo(
                                target.Desc.DeviceName,
                                friendly,
                                monRect,
                                hdrEnabled,
                                whiteScale,
                                whiteNits,
                                87,
                                target.Desc.ColorSpace,
                                (int)target.Desc.BitsPerColor,
                                target.Desc.MaxLuminance,
                                UsedGdiFallback: true));
                        }
                    }
                }
                finally
                {
                    canvas.UnlockBits(bmpData);
                    _pokeWindow?.HideQuietly();
                }

                sw.Stop();
                return new CaptureResult
                {
                    Canvas = canvas,
                    VirtualBounds = virtualBounds,
                    Monitors = monitorInfos,
                    CaptureMilliseconds = sw.Elapsed.TotalMilliseconds
                };
            }
            catch
            {
                canvas.Dispose();
                throw;
            }
            finally
            {
                foreach (var target in outputTargets)
                {
                    Marshal.Release(target.Output);
                    Marshal.Release(target.Adapter);
                }
            }
        }
        finally
        {
            if (prevDpi != IntPtr.Zero)
            {
                SetThreadDpiAwarenessContext(prevDpi);
            }
        }
    }

    /// <summary>
    /// Runs a real GPU D3D11 staging readback + HdrToneMapper conversion test for diagnostics/verification.
    /// </summary>
    public static unsafe double BenchmarkD3D11StagingReadback(
        int width,
        int height,
        float whiteScale,
        ColorMode mode,
        out byte recoveredR,
        out byte recoveredG,
        out byte recoveredB)
    {
        int hr = D3D11CreateDevice(
            IntPtr.Zero,
            D3D_DRIVER_TYPE_HARDWARE,
            IntPtr.Zero,
            D3D11_CREATE_DEVICE_BGRA_SUPPORT,
            IntPtr.Zero,
            0,
            D3D11_SDK_VERSION,
            out IntPtr device,
            out _,
            out IntPtr context);

        if (hr != S_OK)
        {
            throw new InvalidOperationException($"D3D11CreateDevice failed: 0x{hr:X8}");
        }

        try
        {
            var createTex = GetVtbl<CreateTexture2DDelegate>(device, 5);
            var map = GetVtbl<MapDelegate>(context, 14);
            var unmap = GetVtbl<UnmapDelegate>(context, 15);
            var copyRes = GetVtbl<CopyResourceDelegate>(context, 47);

            ushort[] rawPixels = new ushort[width * height * 4];
            // Seed pixel 0 with sRGB (255, 204, 118) boosted by whiteScale.
            rawPixels[0] = BitConverter.HalfToUInt16Bits((Half)(HdrToneMapper.SrgbToLinear(255f / 255f) * whiteScale));
            rawPixels[1] = BitConverter.HalfToUInt16Bits((Half)(HdrToneMapper.SrgbToLinear(204f / 255f) * whiteScale));
            rawPixels[2] = BitConverter.HalfToUInt16Bits((Half)(HdrToneMapper.SrgbToLinear(118f / 255f) * whiteScale));
            rawPixels[3] = BitConverter.HalfToUInt16Bits((Half)1.0f);

            byte[] outBgra = new byte[width * height * 4];

            fixed (ushort* pInit = rawPixels)
            fixed (byte* pOut = outBgra)
            {
                var initData = new D3D11_SUBRESOURCE_DATA
                {
                    pSysMem = (IntPtr)pInit,
                    SysMemPitch = (uint)(width * 8),
                    SysMemSlicePitch = 0
                };

                var srcDesc = new D3D11_TEXTURE2D_DESC
                {
                    Width = (uint)width,
                    Height = (uint)height,
                    MipLevels = 1,
                    ArraySize = 1,
                    Format = 10,
                    SampleCount = 1,
                    Usage = 0
                };

                var stgDesc = new D3D11_TEXTURE2D_DESC
                {
                    Width = (uint)width,
                    Height = (uint)height,
                    MipLevels = 1,
                    ArraySize = 1,
                    Format = 10,
                    SampleCount = 1,
                    Usage = D3D11_USAGE_STAGING,
                    CpuAccessFlags = D3D11_CPU_ACCESS_READ
                };

                IntPtr initPtr = Marshal.AllocHGlobal(Marshal.SizeOf<D3D11_SUBRESOURCE_DATA>());
                IntPtr srcTex = IntPtr.Zero;
                IntPtr stgTex = IntPtr.Zero;
                try
                {
                    Marshal.StructureToPtr(initData, initPtr, false);
                    int hrSrc = createTex(device, ref srcDesc, initPtr, out srcTex);
                    int hrStg = createTex(device, ref stgDesc, IntPtr.Zero, out stgTex);
                    if (hrSrc != S_OK || hrStg != S_OK)
                    {
                        throw new InvalidOperationException($"CreateTexture2D failed: src=0x{hrSrc:X8}, stg=0x{hrStg:X8}");
                    }

                    // Warm LUT so timing measures frame readback + tone map cleanly.
                    _ = HdrToneMapper.GetOrCreateFp16ToSrgbLut(whiteScale);

                    var sw = System.Diagnostics.Stopwatch.StartNew();
                    copyRes(context, stgTex, srcTex);
                    int hrMap = map(context, stgTex, 0, D3D11_MAP_READ, 0, out D3D11_MAPPED_SUBRESOURCE mapped);
                    if (hrMap != S_OK)
                    {
                        throw new InvalidOperationException($"Map failed: 0x{hrMap:X8}");
                    }

                    try
                    {
                        HdrToneMapper.ConvertToBgra32(
                            mapped.pData,
                            (int)mapped.RowPitch,
                            width,
                            height,
                            10,
                            12,
                            1,
                            whiteScale,
                            mode,
                            (IntPtr)pOut,
                            width * 4,
                            0,
                            0,
                            width,
                            height);
                    }
                    finally
                    {
                        unmap(context, stgTex, 0);
                    }
                    sw.Stop();

                    recoveredB = outBgra[0];
                    recoveredG = outBgra[1];
                    recoveredR = outBgra[2];
                    return sw.Elapsed.TotalMilliseconds;
                }
                finally
                {
                    if (stgTex != IntPtr.Zero) Marshal.Release(stgTex);
                    if (srcTex != IntPtr.Zero) Marshal.Release(srcTex);
                    Marshal.FreeHGlobal(initPtr);
                }
            }
        }
        finally
        {
            Marshal.Release(context);
            Marshal.Release(device);
        }
    }

    private CachedDevice GetOrCreateDevice(IntPtr adapter, long adapterLuid)
    {
        if (_deviceCache.TryGetValue(adapterLuid, out CachedDevice? cached))
        {
            return cached;
        }

        int hr = D3D11CreateDevice(
            adapter,
            D3D_DRIVER_TYPE_UNKNOWN,
            IntPtr.Zero,
            D3D11_CREATE_DEVICE_BGRA_SUPPORT,
            IntPtr.Zero,
            0,
            D3D11_SDK_VERSION,
            out IntPtr device,
            out _,
            out IntPtr context);

        if (hr != S_OK)
        {
            throw new InvalidOperationException($"D3D11CreateDevice failed: 0x{hr:X8}");
        }

        cached = new CachedDevice { Device = device, Context = context };
        _deviceCache[adapterLuid] = cached;
        return cached;
    }

    private void InvalidateDevice(long adapterLuid)
    {
        if (_deviceCache.Remove(adapterLuid, out CachedDevice? cached))
        {
            if (cached.Context != IntPtr.Zero) Marshal.Release(cached.Context);
            if (cached.Device != IntPtr.Zero) Marshal.Release(cached.Device);
        }
    }

    private bool TryCaptureOutputDxgi(
        IntPtr adapter,
        long adapterLuid,
        IntPtr output,
        DXGI_OUTPUT_DESC1 desc,
        float whiteScale,
        ColorMode mode,
        IntPtr dstCanvasPtr,
        int dstCanvasStride,
        int dstOffsetX,
        int dstOffsetY,
        int logicalWidth,
        int logicalHeight,
        out uint capturedFormat)
    {
        capturedFormat = 0;

        for (int deviceAttempt = 0; deviceAttempt < 2; deviceAttempt++)
        {
            CachedDevice dev;
            try
            {
                dev = GetOrCreateDevice(adapter, adapterLuid);
            }
            catch
            {
                return false;
            }

            if (!TryDuplicateOutput(output, dev.Device, out IntPtr dupl, out int dupHr))
            {
                uint uhr = (uint)dupHr;
                if (uhr is DXGI_ERROR_DEVICE_REMOVED or DXGI_ERROR_DEVICE_RESET or DXGI_ERROR_ACCESS_LOST)
                {
                    InvalidateDevice(adapterLuid);
                    continue;
                }

                return false;
            }

            try
            {
                var acquire = GetVtbl<AcquireNextFrameDelegate>(dupl, 8);
                var releaseFrame = GetVtbl<ReleaseFrameDelegate>(dupl, 14);

                for (int frameAttempt = 0; frameAttempt < 4; frameAttempt++)
                {
                    uint timeout = frameAttempt == 0 ? 40u : 100u;
                    int ahr = acquire(dupl, timeout, out DXGI_OUTDUPL_FRAME_INFO frameInfo, out IntPtr desktopResource);

                    if (ahr == S_OK)
                    {
                        if (frameInfo.LastPresentTime > 0 && desktopResource != IntPtr.Zero)
                        {
                            try
                            {
                                return CopyAndConvertFrame(
                                    dev,
                                    dupl,
                                    releaseFrame,
                                    desktopResource,
                                    desc,
                                    whiteScale,
                                    mode,
                                    dstCanvasPtr,
                                    dstCanvasStride,
                                    dstOffsetX,
                                    dstOffsetY,
                                    logicalWidth,
                                    logicalHeight,
                                    out capturedFormat);
                            }
                            catch
                            {
                                Marshal.Release(desktopResource);
                                releaseFrame(dupl);
                                throw;
                            }
                        }

                        if (desktopResource != IntPtr.Zero)
                        {
                            Marshal.Release(desktopResource);
                        }
                        releaseFrame(dupl);
                    }
                    else if ((uint)ahr != DXGI_ERROR_WAIT_TIMEOUT)
                    {
                        uint uhr = (uint)ahr;
                        if (uhr is DXGI_ERROR_DEVICE_REMOVED or DXGI_ERROR_DEVICE_RESET or DXGI_ERROR_ACCESS_LOST)
                        {
                            InvalidateDevice(adapterLuid);
                            break;
                        }

                        return false;
                    }

                    // Screen is static: nudge DWM on this monitor so it emits a frame on next VBlank.
                    _pokeWindow ??= new DwmPokeWindow();
                    _pokeWindow.Poke(desc.DesktopCoordinates.ToRectangle());
                }
            }
            finally
            {
                Marshal.Release(dupl);
            }
        }

        return false;
    }

    private static bool TryDuplicateOutput(IntPtr output, IntPtr d3dDevice, out IntPtr dupl, out int hr)
    {
        dupl = IntPtr.Zero;
        var qiOut = GetVtbl<QueryInterfaceDelegate>(output, 0);

        Guid iidOut5 = IidDxgiOutput5;
        if (qiOut(output, ref iidOut5, out IntPtr output5) == S_OK)
        {
            try
            {
                var dup1 = GetVtbl<DuplicateOutput1Delegate>(output5, 26);
                hr = dup1(output5, d3dDevice, 0, (uint)PreferredFormats.Length, PreferredFormats, out dupl);
                if (hr == S_OK && dupl != IntPtr.Zero)
                {
                    return true;
                }
            }
            finally
            {
                Marshal.Release(output5);
            }
        }

        Guid iidOut1 = IidDxgiOutput1;
        hr = qiOut(output, ref iidOut1, out IntPtr output1);
        if (hr == S_OK)
        {
            try
            {
                var dup = GetVtbl<DuplicateOutputDelegate>(output1, 22);
                hr = dup(output1, d3dDevice, out dupl);
                return hr == S_OK && dupl != IntPtr.Zero;
            }
            finally
            {
                Marshal.Release(output1);
            }
        }

        return false;
    }

    private static bool CopyAndConvertFrame(
        CachedDevice dev,
        IntPtr dupl,
        ReleaseFrameDelegate releaseFrame,
        IntPtr desktopResource,
        DXGI_OUTPUT_DESC1 outputDesc,
        float whiteScale,
        ColorMode mode,
        IntPtr dstCanvasPtr,
        int dstCanvasStride,
        int dstOffsetX,
        int dstOffsetY,
        int logicalWidth,
        int logicalHeight,
        out uint capturedFormat)
    {
        capturedFormat = 0;

        var qiRes = GetVtbl<QueryInterfaceDelegate>(desktopResource, 0);
        Guid iidTex = IidD3D11Texture2D;
        if (qiRes(desktopResource, ref iidTex, out IntPtr srcTex) != S_OK)
        {
            Marshal.Release(desktopResource);
            releaseFrame(dupl);
            return false;
        }

        IntPtr stagingTex = IntPtr.Zero;
        D3D11_TEXTURE2D_DESC texDesc;
        try
        {
            var getDesc = GetVtbl<GetTextureDescDelegate>(srcTex, 10);
            getDesc(srcTex, out texDesc);
            capturedFormat = texDesc.Format;

            var stagingDesc = new D3D11_TEXTURE2D_DESC
            {
                Width = texDesc.Width,
                Height = texDesc.Height,
                MipLevels = 1,
                ArraySize = 1,
                Format = texDesc.Format,
                SampleCount = 1,
                SampleQuality = 0,
                Usage = D3D11_USAGE_STAGING,
                BindFlags = 0,
                CpuAccessFlags = D3D11_CPU_ACCESS_READ,
                MiscFlags = 0
            };

            var createTex = GetVtbl<CreateTexture2DDelegate>(dev.Device, 5);
            if (createTex(dev.Device, ref stagingDesc, IntPtr.Zero, out stagingTex) != S_OK || stagingTex == IntPtr.Zero)
            {
                return false;
            }

            var copyRes = GetVtbl<CopyResourceDelegate>(dev.Context, 47);
            copyRes(dev.Context, stagingTex, srcTex);
        }
        finally
        {
            Marshal.Release(srcTex);
            Marshal.Release(desktopResource);
            releaseFrame(dupl);
        }

        try
        {
            var map = GetVtbl<MapDelegate>(dev.Context, 14);
            var unmap = GetVtbl<UnmapDelegate>(dev.Context, 15);
            if (map(dev.Context, stagingTex, 0, D3D11_MAP_READ, 0, out D3D11_MAPPED_SUBRESOURCE mapped) != S_OK)
            {
                return false;
            }

            try
            {
                HdrToneMapper.ConvertToBgra32(
                    mapped.pData,
                    (int)mapped.RowPitch,
                    (int)texDesc.Width,
                    (int)texDesc.Height,
                    texDesc.Format,
                    outputDesc.ColorSpace,
                    outputDesc.Rotation,
                    whiteScale,
                    mode,
                    dstCanvasPtr,
                    dstCanvasStride,
                    dstOffsetX,
                    dstOffsetY,
                    logicalWidth,
                    logicalHeight);
                return true;
            }
            finally
            {
                unmap(dev.Context, stagingTex, 0);
            }
        }
        finally
        {
            Marshal.Release(stagingTex);
        }
    }

    private static unsafe void CopyOutputViaGdiFallback(
        Rectangle monitorBounds,
        IntPtr dstCanvasPtr,
        int dstCanvasStride,
        int dstOffsetX,
        int dstOffsetY)
    {
        using var tmp = new Bitmap(monitorBounds.Width, monitorBounds.Height, PixelFormat.Format32bppPArgb);
        using (var g = Graphics.FromImage(tmp))
        {
            g.CopyFromScreen(monitorBounds.Location, Point.Empty, monitorBounds.Size, CopyPixelOperation.SourceCopy);
        }

        BitmapData srcData = tmp.LockBits(new Rectangle(0, 0, tmp.Width, tmp.Height), ImageLockMode.ReadOnly, PixelFormat.Format32bppPArgb);
        try
        {
            byte* sBase = (byte*)srcData.Scan0;
            byte* dBase = (byte*)dstCanvasPtr;
            int rowBytes = tmp.Width * 4;

            for (int y = 0; y < tmp.Height; y++)
            {
                byte* sRow = sBase + (long)y * srcData.Stride;
                byte* dRow = dBase + (long)(dstOffsetY + y) * dstCanvasStride + (long)dstOffsetX * 4;
                Buffer.MemoryCopy(sRow, dRow, rowBytes, rowBytes);
                for (int x = 0; x < tmp.Width; x++)
                {
                    dRow[x * 4 + 3] = 255;
                }
            }
        }
        finally
        {
            tmp.UnlockBits(srcData);
        }
    }

    private static T GetVtbl<T>(IntPtr comPtr, int slotIndex) where T : Delegate
    {
        IntPtr vtbl = Marshal.ReadIntPtr(comPtr);
        IntPtr fnPtr = Marshal.ReadIntPtr(vtbl, slotIndex * IntPtr.Size);
        return Marshal.GetDelegateForFunctionPointer<T>(fnPtr);
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _pokeWindow?.Dispose();
        _pokeWindow = null;

        foreach (var entry in _deviceCache.Values)
        {
            if (entry.Context != IntPtr.Zero) Marshal.Release(entry.Context);
            if (entry.Device != IntPtr.Zero) Marshal.Release(entry.Device);
        }
        _deviceCache.Clear();
    }
}
