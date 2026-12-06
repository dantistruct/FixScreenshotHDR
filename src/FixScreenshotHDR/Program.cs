using System.Runtime.InteropServices;
using System.Text;
using FixScreenshotHDR.Diagnostics;
using FixScreenshotHDR.Notifications;
using FixScreenshotHDR.UI;

namespace FixScreenshotHDR;

internal static class Program
{
    private const int ATTACH_PARENT_PROCESS = -1;
    private const int UOI_NAME = 2;
    private static readonly IntPtr DpiAwarenessPerMonitorV2 = new(-4);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool AttachConsole(int dwProcessId);

    [DllImport("user32.dll")]
    private static extern IntPtr SetProcessDpiAwarenessContext(IntPtr dpiContext);

    [DllImport("user32.dll")]
    private static extern IntPtr GetThreadDesktop(uint dwThreadId);

    [DllImport("kernel32.dll")]
    private static extern uint GetCurrentThreadId();

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool GetUserObjectInformation(
        IntPtr hObj,
        int nIndex,
        StringBuilder pvInfo,
        int nLength,
        out int lpnLengthNeeded);

    [STAThread]
    private static int Main(string[] args)
    {
        SetProcessDpiAwarenessContext(DpiAwarenessPerMonitorV2);

        if (args.Any(a => string.Equals(a, "--ToastActivated", StringComparison.OrdinalIgnoreCase)))
        {
            return WindowsToastService.RunStandaloneActivationPump();
        }

        if (args.Length > 0)
        {
            if (!Console.IsOutputRedirected)
            {
                AttachConsole(ATTACH_PARENT_PROCESS);
            }

            if (args.Any(a => string.Equals(a, "--status", StringComparison.OrdinalIgnoreCase)))
            {
                return SelfTestRunner.RunStatus();
            }

            if (args.Any(a => string.Equals(a, "--self-test", StringComparison.OrdinalIgnoreCase)))
            {
                return SelfTestRunner.RunSelfTests();
            }

            int previewIdx = Array.FindIndex(args, a => string.Equals(a, "--render-preview", StringComparison.OrdinalIgnoreCase));
            if (previewIdx >= 0)
            {
                string outDir = previewIdx + 1 < args.Length ? args[previewIdx + 1] : Environment.CurrentDirectory;
                return SelfTestRunner.RenderPreview(outDir);
            }

            if (args.Any(a => string.Equals(a, "--stop", StringComparison.OrdinalIgnoreCase)))
            {
                if (EventWaitHandle.TryOpenExisting(@"Local\FixScreenshotHDR_Shutdown", out EventWaitHandle? shutdownEvent))
                {
                    using (shutdownEvent)
                    {
                        shutdownEvent.Set();
                    }
                }
                return 0;
            }

            if (args.Any(a => string.Equals(a, "--help", StringComparison.OrdinalIgnoreCase) || a == "-h" || a == "/?"))
            {
                Console.WriteLine("FixScreenshotHDR - Fast SDR-corrected screenshot tool for Windows HDR");
                Console.WriteLine("Usage:");
                Console.WriteLine("  FixScreenshotHDR.exe             Open Control Center UI (or bring existing window to front)");
                Console.WriteLine("  FixScreenshotHDR.exe --minimized Start silently in system tray (used by Windows startup)");
                Console.WriteLine("  FixScreenshotHDR.exe --snip      Trigger an immediate screenshot snip on a running instance");
                Console.WriteLine("  FixScreenshotHDR.exe --status    Display active monitors, HDR mode, and SDRWhiteLevel");
                Console.WriteLine("  FixScreenshotHDR.exe --self-test Run automated tone-mapping and D3D11 pipeline verification");
                Console.WriteLine("  FixScreenshotHDR.exe --stop      Gracefully exit a running background tray instance");
                return 0;
            }
        }

        bool startMinimized = args.Any(a =>
            string.Equals(a, "--minimized", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(a, "--startup", StringComparison.OrdinalIgnoreCase));
        bool requestSnip = args.Any(a => string.Equals(a, "--snip", StringComparison.OrdinalIgnoreCase));

        string desktopName = GetSanitizedDesktopName();
        string mutexName = $@"Local\FixScreenshotHDR_Instance_{desktopName}";

        using var instanceMutex = new Mutex(initiallyOwned: true, mutexName, out bool createdNew);
        if (!createdNew)
        {
            if (requestSnip)
            {
                string triggerEventName = $@"Local\FixScreenshotHDR_Trigger_{desktopName}";
                if (EventWaitHandle.TryOpenExisting(triggerEventName, out EventWaitHandle? existingTrigger))
                {
                    using (existingTrigger)
                    {
                        existingTrigger.Set();
                    }
                }
            }
            else if (!startMinimized)
            {
                string showUiEventName = $@"Local\FixScreenshotHDR_ShowUI_{desktopName}";
                if (EventWaitHandle.TryOpenExisting(showUiEventName, out EventWaitHandle? existingShowUi))
                {
                    using (existingShowUi)
                    {
                        existingShowUi.Set();
                    }
                }
            }
            return 0;
        }

        Application.EnableVisualStyles();
        Application.SetCompatibleTextRenderingDefault(false);
        Application.SetHighDpiMode(HighDpiMode.PerMonitorV2);

        using var context = new TrayApplicationContext(desktopName, startMinimized);
        Application.Run(context);
        return 0;
    }

    private static string GetSanitizedDesktopName()
    {
        try
        {
            IntPtr hDesk = GetThreadDesktop(GetCurrentThreadId());
            if (hDesk != IntPtr.Zero)
            {
                var sb = new StringBuilder(256);
                if (GetUserObjectInformation(hDesk, UOI_NAME, sb, sb.Capacity, out _))
                {
                    string raw = sb.ToString();
                    if (!string.IsNullOrWhiteSpace(raw))
                    {
                        var clean = new StringBuilder(raw.Length);
                        foreach (char ch in raw)
                        {
                            clean.Append(char.IsLetterOrDigit(ch) || ch == '_' || ch == '-' ? ch : '_');
                        }
                        return clean.ToString();
                    }
                }
            }
        }
        catch
        {
            // Fall back to Default desktop scope.
        }

        return "Default";
    }
}
