using System.Diagnostics;
using System.Drawing;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using FixScreenshotHDR.Capture;
using FixScreenshotHDR.Config;
using FixScreenshotHDR.Display;
using FixScreenshotHDR.Hotkeys;
using FixScreenshotHDR.Imaging;
using FixScreenshotHDR.Integration;
using FixScreenshotHDR.Notifications;
using FixScreenshotHDR.UI;
using Microsoft.Win32;
using ColorMode = FixScreenshotHDR.Config.ColorMode;

namespace FixScreenshotHDR.Diagnostics;

public static class SelfTestRunner
{
    public static int RunStatus()
    {
        var ccdDisplays = DisplayColorInfo.QueryActiveDisplays();
        var dxgiMonitors = DxgiScreenCapturer.ProbeMonitors();

        Console.WriteLine("FixScreenshotHDR Display & HDR Telemetry");
        Console.WriteLine("========================================");

        if (dxgiMonitors.Count == 0 && ccdDisplays.Count == 0)
        {
            Console.WriteLine("No active monitors detected.");
            return 1;
        }

        if (dxgiMonitors.Count > 0)
        {
            foreach (var m in dxgiMonitors)
            {
                ccdDisplays.TryGetValue(m.DeviceName, out DisplayColorRecord? ccd);
                uint raw = ccd?.SdrWhiteLevelRaw ?? 1000u;
                Console.WriteLine(
                    $"{m.DeviceName} ({m.FriendlyName}): Bounds=({m.Bounds.Left},{m.Bounds.Top})-({m.Bounds.Right},{m.Bounds.Bottom}) " +
                    $"[{m.Bounds.Width}x{m.Bounds.Height}] | HDR={m.AdvancedColorEnabled} | BPC={m.BitsPerColor} | " +
                    $"SDRWhiteLevel={raw} ({m.WhiteScale:F3}x = {m.SdrWhiteNits:F1} nits) | MaxLum={m.MaxLuminance:F1} nits");
            }
        }
        else
        {
            foreach (var kv in ccdDisplays)
            {
                var c = kv.Value;
                Console.WriteLine(
                    $"{c.GdiDeviceName} ({c.FriendlyName}): HDR={c.AdvancedColorEnabled} | BPC={c.BitsPerColorChannel} | " +
                    $"SDRWhiteLevel={c.SdrWhiteLevelRaw} ({c.WhiteScale:F3}x = {c.SdrWhiteNits:F1} nits)");
            }
        }

        return 0;
    }

    public static int RunSelfTests()
    {
        Console.WriteLine("FixScreenshotHDR Self-Test Suite");
        Console.WriteLine("================================");

        var tests = new (string Name, Func<string> Action)[]
        {
            ("1. Live Display CCD Telemetry", TestLiveCcdTelemetry),
            ("2. Exact SDR Color & 0..255 Ramp Recovery (3.75x & 4.25x)", TestExactSdrRecovery),
            ("3. HDR Highlight Roll-Off Monotonicity & Hue Preservation", TestHdrRollOff),
            ("4. Multi-Monitor Negative Bounds & Display Rotation", TestMultiMonitorAndRotation),
            ("5. GPU D3D11 Staging Readback & 1440p Speed Benchmark", TestGpuD3D11ReadbackAndSpeed),
            ("6. Lossless PNG & Settings Serialization Round-Trip", TestPngAndSettingsRoundTrip),
            ("7. Windows Notification Center & Snipping Tool Editor Integration", TestWindowsNotificationAndSnippingIntegration),
            ("8. Master ON/OFF Hook Toggle & MainForm UI Smoke Verification", TestMasterToggleAndMainFormUi),
            ("9. Neutral Gray Overlay & 240Hz Dirty-Rect Drag Performance", TestOverlayNeutralGrayAndSpeed)
        };

        int failures = 0;
        foreach (var (name, action) in tests)
        {
            try
            {
                string detail = action();
                Console.WriteLine($"[PASS] {name}: {detail}");
            }
            catch (Exception ex)
            {
                failures++;
                Console.WriteLine($"[FAIL] {name}: {ex.Message}");
            }
        }

        Console.WriteLine($"Result: {tests.Length - failures}/{tests.Length} passed.");
        return failures == 0 ? 0 : 1;
    }

    private static string TestLiveCcdTelemetry()
    {
        var displays = DisplayColorInfo.QueryActiveDisplays();
        if (displays.Count == 0)
        {
            throw new InvalidOperationException("QueryActiveDisplays returned 0 active paths.");
        }

        foreach (var d in displays.Values)
        {
            if (d.WhiteScale < 0.5f || d.WhiteScale > 20.0f)
            {
                throw new InvalidOperationException($"Invalid WhiteScale {d.WhiteScale} on {d.GdiDeviceName}.");
            }
        }

        string summary = string.Join(", ", displays.Values.Select(d =>
            $"{d.FriendlyName}({(d.AdvancedColorEnabled ? $"HDR {d.WhiteScale:F2}x/{d.SdrWhiteNits:F0}nits" : "SDR")})"));
        return $"{displays.Count} active path(s): {summary}";
    }

    private static unsafe string TestExactSdrRecovery()
    {
        float[] scales = [3.75f, 4.25f];
        var keyColors = new (byte R, byte G, byte B, string Label)[]
        {
            (255, 255, 255, "PureWhite"),
            (204, 204, 204, "WhitepagesBorder"),
            (118, 118, 118, "UnselectedTabGray"),
            (29, 78, 216, "BrandBlue"),
            (30, 41, 59, "DarkUI")
        };

        int maxRampDiff = 0;
        foreach (float scale in scales)
        {
            // Verify 0..255 gray ramp
            int count = 256;
            ushort[] fp16 = new ushort[count * 4];
            byte[] bgra = new byte[count * 4];

            for (int i = 0; i < count; i++)
            {
                float lin = HdrToneMapper.SrgbToLinear(i / 255.0f) * scale;
                ushort h = BitConverter.HalfToUInt16Bits((Half)lin);
                fp16[i * 4 + 0] = h;
                fp16[i * 4 + 1] = h;
                fp16[i * 4 + 2] = h;
                fp16[i * 4 + 3] = BitConverter.HalfToUInt16Bits((Half)1.0f);
            }

            fixed (ushort* pSrc = fp16)
            fixed (byte* pDst = bgra)
            {
                HdrToneMapper.ConvertToBgra32(
                    (IntPtr)pSrc, count * 8, count, 1, 10, 12, 1, scale, ColorMode.SdrExact,
                    (IntPtr)pDst, count * 4, 0, 0, count, 1);
            }

            for (int i = 0; i < count; i++)
            {
                int diff = Math.Abs(bgra[i * 4 + 2] - i);
                if (diff > maxRampDiff) maxRampDiff = diff;
                if (diff > 1)
                {
                    throw new InvalidOperationException($"Scale {scale:F2}x ramp[{i}] recovered {bgra[i * 4 + 2]} (diff={diff}).");
                }
            }

            // Verify key RGB colors with 0 error
            ushort[] keySrc = new ushort[keyColors.Length * 4];
            byte[] keyDst = new byte[keyColors.Length * 4];
            for (int i = 0; i < keyColors.Length; i++)
            {
                var c = keyColors[i];
                keySrc[i * 4 + 0] = BitConverter.HalfToUInt16Bits((Half)(HdrToneMapper.SrgbToLinear(c.R / 255f) * scale));
                keySrc[i * 4 + 1] = BitConverter.HalfToUInt16Bits((Half)(HdrToneMapper.SrgbToLinear(c.G / 255f) * scale));
                keySrc[i * 4 + 2] = BitConverter.HalfToUInt16Bits((Half)(HdrToneMapper.SrgbToLinear(c.B / 255f) * scale));
                keySrc[i * 4 + 3] = BitConverter.HalfToUInt16Bits((Half)1.0f);
            }

            fixed (ushort* pSrc = keySrc)
            fixed (byte* pDst = keyDst)
            {
                HdrToneMapper.ConvertToBgra32(
                    (IntPtr)pSrc, keyColors.Length * 8, keyColors.Length, 1, 10, 12, 1, scale, ColorMode.SdrExact,
                    (IntPtr)pDst, keyColors.Length * 4, 0, 0, keyColors.Length, 1);
            }

            for (int i = 0; i < keyColors.Length; i++)
            {
                var exp = keyColors[i];
                byte r = keyDst[i * 4 + 2];
                byte g = keyDst[i * 4 + 1];
                byte b = keyDst[i * 4 + 0];
                if (r != exp.R || g != exp.G || b != exp.B)
                {
                    throw new InvalidOperationException(
                        $"Scale {scale:F2}x {exp.Label}: expected ({exp.R},{exp.G},{exp.B}), got ({r},{g},{b}).");
                }
            }
        }

        return $"0..255 ramp max error = {maxRampDiff} LSB; all 5 key colors matched 0-error at 3.75x and 4.25x";
    }

    private static unsafe string TestHdrRollOff()
    {
        const float scale = 3.75f;
        float[] levels = [1.0f, 1.5f, 3.0f, 8.0f];
        ushort[] src = new ushort[(levels.Length + 1) * 4];
        byte[] dst = new byte[(levels.Length + 1) * 4];

        for (int i = 0; i < levels.Length; i++)
        {
            ushort h = BitConverter.HalfToUInt16Bits((Half)(levels[i] * scale));
            src[i * 4 + 0] = h;
            src[i * 4 + 1] = h;
            src[i * 4 + 2] = h;
            src[i * 4 + 3] = BitConverter.HalfToUInt16Bits((Half)1.0f);
        }

        // Colored super-white highlight: R=4.0x, G=2.0x, B=0.5x relative to whiteScale
        int ci = levels.Length;
        src[ci * 4 + 0] = BitConverter.HalfToUInt16Bits((Half)(4.0f * scale));
        src[ci * 4 + 1] = BitConverter.HalfToUInt16Bits((Half)(2.0f * scale));
        src[ci * 4 + 2] = BitConverter.HalfToUInt16Bits((Half)(0.5f * scale));
        src[ci * 4 + 3] = BitConverter.HalfToUInt16Bits((Half)1.0f);

        fixed (ushort* pSrc = src)
        fixed (byte* pDst = dst)
        {
            HdrToneMapper.ConvertToBgra32(
                (IntPtr)pSrc, (levels.Length + 1) * 8, levels.Length + 1, 1, 10, 12, 1, scale, ColorMode.HdrHighlightRollOff,
                (IntPtr)pDst, (levels.Length + 1) * 4, 0, 0, levels.Length + 1, 1);
        }

        byte v10 = dst[0 * 4 + 2];
        byte v15 = dst[1 * 4 + 2];
        byte v30 = dst[2 * 4 + 2];
        byte v80 = dst[3 * 4 + 2];

        if (!(v10 < v15 && v15 < v30 && v30 < v80 && v80 <= 255))
        {
            throw new InvalidOperationException($"Monotonic ordering failed: 1.0x={v10}, 1.5x={v15}, 3.0x={v30}, 8.0x={v80}.");
        }

        byte cr = dst[ci * 4 + 2];
        byte cg = dst[ci * 4 + 1];
        byte cb = dst[ci * 4 + 0];
        if (!(cr > cg && cg > cb))
        {
            throw new InvalidOperationException($"Hue preservation failed on colored highlight: R={cr}, G={cg}, B={cb}.");
        }

        return $"Highlights ({v10} < {v15} < {v30} < {v80}), colored HDR hue preserved ({cr},{cg},{cb})";
    }

    private static unsafe string TestMultiMonitorAndRotation()
    {
        // Simulated dual-monitor canvas: DISPLAY2 (-2560,0,2560,1440) @ 4.25x, DISPLAY1 (0,0,2560,1440) @ 3.75x
        const int monW = 2560;
        const int monH = 1440;
        const int canvasW = 5120;
        const int canvasH = 1440;

        byte[] canvas = new byte[canvasW * canvasH * 4];
        ushort[] mon2Src = new ushort[monW * monH * 4];
        ushort[] mon1Src = new ushort[monW * monH * 4];

        // Fill right edge of DISPLAY2 (x=2559, y=0) with (204, 204, 204) @ 4.25x
        int edge2Idx = (monW - 1) * 4;
        ushort c204_m2 = BitConverter.HalfToUInt16Bits((Half)(HdrToneMapper.SrgbToLinear(204f / 255f) * 4.25f));
        mon2Src[edge2Idx + 0] = c204_m2;
        mon2Src[edge2Idx + 1] = c204_m2;
        mon2Src[edge2Idx + 2] = c204_m2;

        // Fill left edge of DISPLAY1 (x=0, y=0) with (118, 118, 118) @ 3.75x
        ushort c118_m1 = BitConverter.HalfToUInt16Bits((Half)(HdrToneMapper.SrgbToLinear(118f / 255f) * 3.75f));
        mon1Src[0] = c118_m1;
        mon1Src[1] = c118_m1;
        mon1Src[2] = c118_m1;

        fixed (byte* pCanvas = canvas)
        fixed (ushort* pMon2 = mon2Src)
        fixed (ushort* pMon1 = mon1Src)
        {
            HdrToneMapper.ConvertToBgra32(
                (IntPtr)pMon2, monW * 8, monW, monH, 10, 12, 1, 4.25f, ColorMode.SdrExact,
                (IntPtr)pCanvas, canvasW * 4, 0, 0, monW, monH);

            HdrToneMapper.ConvertToBgra32(
                (IntPtr)pMon1, monW * 8, monW, monH, 10, 12, 1, 3.75f, ColorMode.SdrExact,
                (IntPtr)pCanvas, canvasW * 4, 2560, 0, monW, monH);
        }

        int seamLeft = 2559 * 4;
        int seamRight = 2560 * 4;
        if (canvas[seamLeft + 2] != 204 || canvas[seamRight + 2] != 118)
        {
            throw new InvalidOperationException(
                $"Multi-monitor seam mismatch: X=2559 R={canvas[seamLeft + 2]} (exp 204), X=2560 R={canvas[seamRight + 2]} (exp 118).");
        }

        // Rotation verification: 4x2 source -> Rotate90 (2x4), Rotate180 (4x2), Rotate270 (2x4)
        // Mark source (sx=0, sy=0) as R=255, (sx=3, sy=0) as G=255, (sx=0, sy=1) as B=255
        ushort[] rotSrc = new ushort[4 * 2 * 4];
        ushort hOne = BitConverter.HalfToUInt16Bits((Half)1.0f);
        rotSrc[0 * 4 + 0] = hOne; // (0,0) R
        rotSrc[3 * 4 + 1] = hOne; // (3,0) G
        rotSrc[4 * 4 + 2] = hOne; // (0,1) B

        byte[] r90 = new byte[2 * 4 * 4];
        byte[] r180 = new byte[4 * 2 * 4];
        byte[] r270 = new byte[2 * 4 * 4];

        fixed (ushort* pRotSrc = rotSrc)
        fixed (byte* p90 = r90)
        fixed (byte* p180 = r180)
        fixed (byte* p270 = r270)
        {
            HdrToneMapper.ConvertToBgra32((IntPtr)pRotSrc, 4 * 8, 4, 2, 10, 12, 2, 1.0f, ColorMode.SdrExact, (IntPtr)p90, 2 * 4, 0, 0, 2, 4);
            HdrToneMapper.ConvertToBgra32((IntPtr)pRotSrc, 4 * 8, 4, 2, 10, 12, 3, 1.0f, ColorMode.SdrExact, (IntPtr)p180, 4 * 4, 0, 0, 4, 2);
            HdrToneMapper.ConvertToBgra32((IntPtr)pRotSrc, 4 * 8, 4, 2, 10, 12, 4, 1.0f, ColorMode.SdrExact, (IntPtr)p270, 2 * 4, 0, 0, 2, 4);
        }

        // Rotate90: (0,0)->(dx=1,dy=0), (3,0)->(dx=1,dy=3), (0,1)->(dx=0,dy=0)
        if (r90[(0 * 2 + 1) * 4 + 2] != 255 || r90[(3 * 2 + 1) * 4 + 1] != 255 || r90[(0 * 2 + 0) * 4 + 0] != 255)
        {
            throw new InvalidOperationException("Rotate90 corner mapping failed.");
        }

        // Rotate180: (0,0)->(dx=3,dy=1), (3,0)->(dx=0,dy=1)
        if (r180[(1 * 4 + 3) * 4 + 2] != 255 || r180[(1 * 4 + 0) * 4 + 1] != 255)
        {
            throw new InvalidOperationException("Rotate180 corner mapping failed.");
        }

        // Rotate270: (0,0)->(dx=0,dy=3), (3,0)->(dx=0,dy=0), (0,1)->(dx=1,dy=3)
        if (r270[(3 * 2 + 0) * 4 + 2] != 255 || r270[(0 * 2 + 0) * 4 + 1] != 255 || r270[(3 * 2 + 1) * 4 + 0] != 255)
        {
            throw new InvalidOperationException("Rotate270 corner mapping failed.");
        }

        return "5120x1440 dual-monitor seam (X=2559/2560) and Rotate90/180/270 verified";
    }

    private static string TestGpuD3D11ReadbackAndSpeed()
    {
        // Warm up JIT/ThreadPool once on a small 64x64 surface, then benchmark 2560x1440.
        _ = DxgiScreenCapturer.BenchmarkD3D11StagingReadback(64, 64, 3.75f, ColorMode.SdrExact, out _, out _, out _);

        double ms = DxgiScreenCapturer.BenchmarkD3D11StagingReadback(
            2560, 1440, 3.75f, ColorMode.SdrExact,
            out byte r, out byte g, out byte b);

        if (r != 255 || g != 204 || b != 118)
        {
            throw new InvalidOperationException($"GPU readback pixel mismatch: expected (255,204,118), got ({r},{g},{b}).");
        }

        if (ms >= 25.0)
        {
            throw new InvalidOperationException($"2560x1440 GPU->SDR readback took {ms:F2} ms (target < 25 ms).");
        }

        return $"2560x1440 GPU staging copy + LUT tone map in {ms:F2} ms; pixel=(255,204,118)";
    }

    private static string TestPngAndSettingsRoundTrip()
    {
        using (var bmp = new Bitmap(16, 16, PixelFormat.Format24bppRgb))
        {
            for (int y = 0; y < 16; y++)
            {
                for (int x = 0; x < 16; x++)
                {
                    bmp.SetPixel(x, y, Color.FromArgb(255, 204, 118));
                }
            }

            using var ms = new MemoryStream();
            bmp.Save(ms, ImageFormat.Png);
            ms.Position = 0;

            using var loaded = new Bitmap(ms);
            Color px = loaded.GetPixel(8, 8);
            if (px.R != 255 || px.G != 204 || px.B != 118)
            {
                throw new InvalidOperationException($"PNG round-trip mismatch: got ({px.R},{px.G},{px.B}).");
            }
        }

        string tempPath = Path.Combine(Path.GetTempPath(), $"FixScreenshotHDR_test_{Guid.NewGuid():N}.json");
        try
        {
            var original = new AppSettings
            {
                ColorMode = ColorMode.HdrHighlightRollOff,
                IsEnabled = false,
                OverrideWinShiftS = false,
                OverridePrintScreen = true,
                EnableBackupHotkeyCtrlShiftS = false,
                AutoSaveToScreenshotsFolder = false,
                ShowCaptureToast = false,
                AutoOpenInSnippingTool = true,
                FirstRunNotificationShown = true
            };
            original.SaveTo(tempPath);

            var reloaded = AppSettings.LoadFrom(tempPath);
            if (reloaded.ColorMode != original.ColorMode ||
                reloaded.IsEnabled != original.IsEnabled ||
                reloaded.OverrideWinShiftS != original.OverrideWinShiftS ||
                reloaded.OverridePrintScreen != original.OverridePrintScreen ||
                reloaded.EnableBackupHotkeyCtrlShiftS != original.EnableBackupHotkeyCtrlShiftS ||
                reloaded.AutoSaveToScreenshotsFolder != original.AutoSaveToScreenshotsFolder ||
                reloaded.ShowCaptureToast != original.ShowCaptureToast ||
                reloaded.AutoOpenInSnippingTool != original.AutoOpenInSnippingTool ||
                reloaded.FirstRunNotificationShown != original.FirstRunNotificationShown)
            {
                throw new InvalidOperationException("AppSettings JSON round-trip mismatch.");
            }
        }
        finally
        {
            if (File.Exists(tempPath))
            {
                File.Delete(tempPath);
            }
        }

        return "Lossless PNG and JSON AppSettings round-trips passed";
    }

    private static string TestWindowsNotificationAndSnippingIntegration()
    {
        WindowsToastRegistrar.EnsureRegistered();

        string clsidBraced = WindowsToastRegistrar.ToastActivatorClsid.ToString("B").ToUpperInvariant();
        using (RegistryKey? aumidKey = Registry.CurrentUser.OpenSubKey($@"Software\Classes\AppUserModelId\{WindowsToastRegistrar.AppUserModelId}"))
        {
            if (aumidKey?.GetValue("CustomActivator") is not string customActivator ||
                !string.Equals(customActivator, clsidBraced, StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidOperationException("HKCU AppUserModelId CustomActivator registration missing.");
            }
        }

        using (RegistryKey? clsidKey = Registry.CurrentUser.OpenSubKey($@"Software\Classes\CLSID\{clsidBraced}\LocalServer32"))
        {
            if (clsidKey?.GetValue(null) is not string serverCmd ||
                !serverCmd.Contains("--ToastActivated", StringComparison.Ordinal))
            {
                throw new InvalidOperationException("HKCU CLSID LocalServer32 registration missing.");
            }
        }

        if (!File.Exists(WindowsToastRegistrar.ShortcutPath))
        {
            throw new InvalidOperationException($"Start Menu shortcut not created at {WindowsToastRegistrar.ShortcutPath}");
        }

        WindowsToastService.VerifyToastXmlAndComLoopback();
        SnippingToolLauncher.VerifyBinding();

        return "AUMID/Shortcut registered, protocol Toast XML + COM loopback + SharedStorageAccessManager verified";
    }

    public static int RenderPreview(string outputDir)
    {
        Directory.CreateDirectory(outputDir);
        Application.EnableVisualStyles();
        Application.SetCompatibleTextRenderingDefault(false);
        Application.SetHighDpiMode(HighDpiMode.PerMonitorV2);

        using var form = new MainForm();
        form.StartPosition = FormStartPosition.Manual;
        form.ShowInTaskbar = false;
        form.Location = new Point(-20000, -20000);
        form.Show();
        Application.DoEvents();

        void SaveSnap(string fileName, Action setup)
        {
            setup();
            Application.DoEvents();
            using var bmp = new Bitmap(form.Width, form.Height, PixelFormat.Format32bppArgb);
            form.DrawToBitmap(bmp, new Rectangle(0, 0, form.Width, form.Height));
            string path = Path.Combine(outputDir, fileName);
            bmp.Save(path, ImageFormat.Png);
            Console.WriteLine($"Rendered {path} ({bmp.Width}x{bmp.Height})");
        }

        var onSettings = new AppSettings
        {
            IsEnabled = true,
            ColorMode = ColorMode.SdrExact,
            OverrideWinShiftS = true,
            OverridePrintScreen = true,
            EnableBackupHotkeyCtrlShiftS = true,
            AutoSaveToScreenshotsFolder = true,
            ShowCaptureToast = true,
            AutoOpenInSnippingTool = false
        };

        var offSettings = new AppSettings
        {
            IsEnabled = false,
            ColorMode = ColorMode.HdrHighlightRollOff,
            OverrideWinShiftS = true,
            OverridePrintScreen = true,
            EnableBackupHotkeyCtrlShiftS = true,
            AutoSaveToScreenshotsFolder = true,
            ShowCaptureToast = true,
            AutoOpenInSnippingTool = false
        };

        SaveSnap("ui_overview_on.png", () =>
        {
            form.RefreshFromState(onSettings, runAtStartup: true, lastSavedPath: null);
            form.SelectTab(0);
        });

        SaveSnap("ui_overview_off.png", () =>
        {
            form.RefreshFromState(offSettings, runAtStartup: true, lastSavedPath: null);
            form.SelectTab(0);
        });

        SaveSnap("ui_displays.png", () =>
        {
            form.RefreshFromState(onSettings, runAtStartup: true, lastSavedPath: null);
            form.PopulateDisplays();
            form.SelectTab(1);
        });

        SaveSnap("ui_settings.png", () =>
        {
            form.RefreshFromState(onSettings, runAtStartup: true, lastSavedPath: null);
            form.SelectTab(2);
        });

        form.ForceClose();
        return 0;
    }

    private static string TestMasterToggleAndMainFormUi()
    {
        using (var hook = new GlobalShortcutHook(() => { }, startEnabled: true))
        {
            if (!hook.IsEnabled || !hook.IsHookInstalled)
            {
                throw new InvalidOperationException("GlobalShortcutHook failed to install hook when startEnabled=true.");
            }

            hook.SetEnabled(false);
            if (hook.IsEnabled || hook.IsHookInstalled)
            {
                throw new InvalidOperationException("GlobalShortcutHook kept hook installed after SetEnabled(false).");
            }

            hook.SetEnabled(true);
            if (!hook.IsEnabled || !hook.IsHookInstalled)
            {
                throw new InvalidOperationException("GlobalShortcutHook failed to reinstall hook after SetEnabled(true).");
            }
        }

        using var form = new MainForm();
        form.CreateControl();

        var settingsOn = new AppSettings { IsEnabled = true };
        form.RefreshFromState(settingsOn, runAtStartup: false, lastSavedPath: null);
        if (!string.Equals(form.StatusText, "Active", StringComparison.Ordinal))
        {
            throw new InvalidOperationException($"Expected StatusText 'Active', got '{form.StatusText}'.");
        }

        form.SelectTab(1);
        if (form.SelectedTabIndex != 1)
        {
            throw new InvalidOperationException($"Expected tab 1, got {form.SelectedTabIndex}.");
        }

        form.SelectTab(2);
        if (form.SelectedTabIndex != 2)
        {
            throw new InvalidOperationException($"Expected tab 2, got {form.SelectedTabIndex}.");
        }

        form.SelectTab(0);

        var settingsOff = new AppSettings { IsEnabled = false };
        form.RefreshFromState(settingsOff, runAtStartup: true, lastSavedPath: null);
        if (!string.Equals(form.StatusText, "Inactive", StringComparison.Ordinal))
        {
            throw new InvalidOperationException($"Expected StatusText 'Inactive', got '{form.StatusText}'.");
        }

        form.ForceClose();
        return "GlobalShortcutHook ON/OFF/ON and MainForm Active/Inactive + 3-tab switching verified";
    }

    private static string TestOverlayNeutralGrayAndSpeed()
    {
        byte dimWhite = SnipOverlayForm.DimChannel(255);
        byte dimGray = SnipOverlayForm.DimChannel(128);
        byte dimBlack = SnipOverlayForm.DimChannel(0);
        if (dimWhite < 135 || dimWhite > 175 || dimGray != 83 || dimBlack > 16)
        {
            throw new InvalidOperationException(
                $"Unexpected neutral DimChannel values: 255->{dimWhite}, 128->{dimGray}, 0->{dimBlack}.");
        }

        var monitors = DxgiScreenCapturer.ProbeMonitors();
        var hzSummaries = new List<string>(monitors.Count);
        foreach (var mon in monitors)
        {
            int hz = SnipOverlayForm.QueryMonitorRefreshHz(mon.DeviceName);
            if (hz < 60)
            {
                throw new InvalidOperationException($"Monitor {mon.DeviceName} reported invalid refresh rate {hz} Hz.");
            }
            hzSummaries.Add($"{mon.FriendlyName}@{hz}Hz");
        }

        // Warm up JIT/GDI paths once on a compact surface before timing 5120x1440 setup.
        _ = SnipOverlayForm.RunDragBenchmark(width: 256, height: 128, frameCount: 4);

        OverlayBenchmarkResult bench = SnipOverlayForm.RunDragBenchmark(width: 5120, height: 1440, frameCount: 240);

        if (bench.InteriorPixel.R != 255 || bench.InteriorPixel.G != 255 || bench.InteriorPixel.B != 255)
        {
            throw new InvalidOperationException(
                $"Selection interior pixel altered: got ({bench.InteriorPixel.R},{bench.InteriorPixel.G},{bench.InteriorPixel.B}).");
        }

        if (bench.RestoredOutsidePixel.R != bench.RestoredOutsidePixel.G ||
            bench.RestoredOutsidePixel.G != bench.RestoredOutsidePixel.B ||
            bench.RestoredOutsidePixel.R != dimWhite)
        {
            throw new InvalidOperationException(
                $"Dimmed/restored outside pixel is not neutral gray ({dimWhite},{dimWhite},{dimWhite}): " +
                $"got ({bench.RestoredOutsidePixel.R},{bench.RestoredOutsidePixel.G},{bench.RestoredOutsidePixel.B}).");
        }

        if (bench.BorderPixel.R != 255 || bench.BorderPixel.G != 255 || bench.BorderPixel.B != 255)
        {
            throw new InvalidOperationException(
                $"Inner selection border pixel expected white (255,255,255), got ({bench.BorderPixel.R},{bench.BorderPixel.G},{bench.BorderPixel.B}).");
        }

        if (bench.OuterBorderPixel.R != 34 || bench.OuterBorderPixel.G != 34 || bench.OuterBorderPixel.B != 34)
        {
            throw new InvalidOperationException(
                $"Outer contrast border pixel expected (34,34,34), got ({bench.OuterBorderPixel.R},{bench.OuterBorderPixel.G},{bench.OuterBorderPixel.B}).");
        }

        if (bench.SetupMs >= 40.0)
        {
            throw new InvalidOperationException(
                $"5120x1440 SnipOverlayForm surface setup took {bench.SetupMs:F2} ms (target < 40 ms).");
        }

        if (bench.AvgDragFrameMs >= 2.0)
        {
            throw new InvalidOperationException(
                $"5120x1440 dirty-rect drag average took {bench.AvgDragFrameMs:F3} ms/frame (target < 2.0 ms).");
        }

        double maxFps = bench.AvgDragFrameMs > 0.001 ? 1000.0 / bench.AvgDragFrameMs : 9999.0;
        string monText = hzSummaries.Count > 0 ? string.Join(", ", hzSummaries) : "Headless@60Hz";
        return $"{monText}; 5120x1440 setup {bench.SetupMs:F1} ms; drag {bench.AvgDragFrameMs:F3} ms/frame (~{maxFps:F0} FPS); " +
               $"neutral dimmed RGB=({bench.RestoredOutsidePixel.R},{bench.RestoredOutsidePixel.G},{bench.RestoredOutsidePixel.B})";
    }
}
