using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using System.Security;
using FixScreenshotHDR.Config;
using FixScreenshotHDR.Integration;

namespace FixScreenshotHDR.Notifications;

[ComImport]
[Guid("53E31837-6600-4A81-9395-75CFFE746F94")]
[InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
public interface INotificationActivationCallback
{
    void Activate(
        [In, MarshalAs(UnmanagedType.LPWStr)] string appUserModelId,
        [In, MarshalAs(UnmanagedType.LPWStr)] string invokedArgs,
        [In] IntPtr data,
        [In] uint count);
}

public static class WindowsToastService
{
    private const uint CLSCTX_LOCAL_SERVER = 4;
    private const uint REGCLS_MULTIPLEUSE = 1;
    private const int S_OK = 0;
    private const int HeroWidth = 728;
    private const int HeroHeight = 364;

    private static readonly Guid IidIUnknown = new("00000000-0000-0000-C000-000000000046");
    private static readonly Guid IidNotificationCallback = new("53E31837-6600-4A81-9395-75CFFE746F94");
    private static readonly Guid IidXmlDocument = new("F7F3A506-1E87-42D6-BCFB-B8C809FA5494");
    private static readonly Guid IidXmlDocumentIo = new("6CD0E74E-EE65-4489-9EBF-CA43E87BA637");
    private static readonly Guid IidToastNotificationFactory = new("04124B20-82C6-4229-B109-FD9ED4662B53");
    private static readonly Guid IidToastNotificationManagerStatics = new("50AC103F-D235-4598-BBEF-98FE4D1A3AD4");
    private static readonly Guid IidToastNotifier = new("75927B93-03F3-41EC-91D3-6E5BAC1B38E7");

    private static readonly object ServerLock = new();
    private static ToastActivatorClassFactory? _classFactory;
    private static uint _registrationCookie;
    private static Action<string>? _activationObserver;

    public static string ToastPreviewsDirectory => Path.Combine(AppSettings.SettingsDirectory, "ToastPreviews");

    #region COM & WinRT Interop

    [ComImport]
    [Guid("00000001-0000-0000-C000-000000000046")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IClassFactory
    {
        [PreserveSig]
        int CreateInstance(IntPtr pUnkOuter, ref Guid riid, out IntPtr ppvObject);

        [PreserveSig]
        int LockServer([MarshalAs(UnmanagedType.Bool)] bool fLock);
    }

    [ComVisible(true)]
    [ClassInterface(ClassInterfaceType.None)]
    private sealed class ToastActivationCallbackImpl : INotificationActivationCallback
    {
        public void Activate(string appUserModelId, string invokedArgs, IntPtr data, uint count)
        {
            Action<string>? observer = _activationObserver;
            if (observer is not null)
            {
                observer(invokedArgs ?? string.Empty);
                return;
            }

            HandleToastArguments(invokedArgs);
        }
    }

    [ComVisible(true)]
    [ClassInterface(ClassInterfaceType.None)]
    private sealed class ToastActivatorClassFactory : IClassFactory
    {
        private readonly ToastActivationCallbackImpl _instance = new();

        public int CreateInstance(IntPtr pUnkOuter, ref Guid riid, out IntPtr ppvObject)
        {
            ppvObject = IntPtr.Zero;
            if (pUnkOuter != IntPtr.Zero)
            {
                return unchecked((int)0x80040110); // CLASS_E_NOAGGREGATION
            }

            if (riid == IidNotificationCallback)
            {
                ppvObject = Marshal.GetComInterfaceForObject(_instance, typeof(INotificationActivationCallback));
                return S_OK;
            }

            if (riid == IidIUnknown)
            {
                ppvObject = Marshal.GetIUnknownForObject(_instance);
                return S_OK;
            }

            return unchecked((int)0x80004002); // E_NOINTERFACE
        }

        public int LockServer(bool fLock) => S_OK;
    }

    [DllImport("ole32.dll", PreserveSig = true)]
    private static extern int CoRegisterClassObject(
        ref Guid rclsid,
        [MarshalAs(UnmanagedType.Interface)] IClassFactory pUnk,
        uint dwClsContext,
        uint flags,
        out uint lpdwRegister);

    [DllImport("ole32.dll", PreserveSig = true)]
    private static extern int CoRevokeClassObject(uint dwRegister);

    [DllImport("ole32.dll", PreserveSig = true)]
    private static extern int CoCreateInstance(
        ref Guid rclsid,
        IntPtr pUnkOuter,
        uint dwClsContext,
        ref Guid riid,
        out IntPtr ppv);

    [DllImport("combase.dll", PreserveSig = true)]
    private static extern int WindowsCreateString(
        [MarshalAs(UnmanagedType.LPWStr)] string sourceString,
        uint length,
        out IntPtr hstring);

    [DllImport("combase.dll", PreserveSig = true)]
    private static extern int WindowsDeleteString(IntPtr hstring);

    [DllImport("combase.dll", PreserveSig = true)]
    private static extern int RoActivateInstance(IntPtr activatableClassId, out IntPtr instance);

    [DllImport("combase.dll", PreserveSig = true)]
    private static extern int RoGetActivationFactory(IntPtr activatableClassId, ref Guid iid, out IntPtr factory);

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate int QueryInterfaceDelegate(IntPtr thisPtr, ref Guid riid, out IntPtr ppv);

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate int LoadXmlDelegate(IntPtr thisPtr, IntPtr xmlHString);

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate int CreateToastNotificationDelegate(IntPtr thisPtr, IntPtr contentXmlDoc, out IntPtr notification);

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate int CreateToastNotifierWithIdDelegate(IntPtr thisPtr, IntPtr applicationIdHString, out IntPtr notifier);

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate int ToastNotifierShowDelegate(IntPtr thisPtr, IntPtr notification);

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate int ToastNotifierGetSettingDelegate(IntPtr thisPtr, out int setting);

    #endregion

    public static void StartActivatorServer()
    {
        lock (ServerLock)
        {
            if (_registrationCookie != 0)
            {
                return;
            }

            _classFactory = new ToastActivatorClassFactory();
            Guid clsid = WindowsToastRegistrar.ToastActivatorClsid;
            int hr = CoRegisterClassObject(
                ref clsid,
                _classFactory,
                CLSCTX_LOCAL_SERVER,
                REGCLS_MULTIPLEUSE,
                out uint cookie);

            if (hr == S_OK)
            {
                _registrationCookie = cookie;
            }
            else
            {
                _classFactory = null;
            }
        }
    }

    public static void StopActivatorServer()
    {
        lock (ServerLock)
        {
            if (_registrationCookie != 0)
            {
                CoRevokeClassObject(_registrationCookie);
                _registrationCookie = 0;
            }
            _classFactory = null;
        }
    }

    /// <summary>
    /// Runs a short STA COM activation pump when Windows launches the app with --ToastActivated.
    /// </summary>
    public static int RunStandaloneActivationPump(int timeoutMs = 4000)
    {
        using var activatedEvent = new ManualResetEventSlim(false);
        _activationObserver = args =>
        {
            try
            {
                HandleToastArguments(args);
            }
            finally
            {
                activatedEvent.Set();
            }
        };

        try
        {
            StartActivatorServer();
            var sw = Stopwatch.StartNew();
            while (!activatedEvent.IsSet && sw.ElapsedMilliseconds < timeoutMs)
            {
                Application.DoEvents();
                Thread.Sleep(15);
            }

            if (activatedEvent.IsSet)
            {
                // Allow COM RPC response to flush back to Shell before revoking class object.
                for (int i = 0; i < 10; i++)
                {
                    Application.DoEvents();
                    Thread.Sleep(15);
                }
            }

            return 0;
        }
        finally
        {
            _activationObserver = null;
            StopActivatorServer();
        }
    }

    public static bool TryShowCaptureToast(Bitmap capturedBitmap, string savedImagePath, bool isTemporary = false)
    {
        try
        {
            string[] tokens = SnippingToolLauncher.CreateSharedAccessTokens(savedImagePath, 2);
            string previewPath = BuildHeroPreviewPng(capturedBitmap);
            string xml = BuildToastXml(
                savedImagePath,
                previewPath,
                capturedBitmap.Width,
                capturedBitmap.Height,
                isTemporary,
                tokens[0],
                tokens[1]);
            bool shown = DispatchToastXml(xml, showNotification: true);

            Task.Run(() =>
            {
                PruneDirectory(ToastPreviewsDirectory, keepCount: 30);
                PruneDirectory(AppSettings.GetRecentCapturesFolder(), keepCount: 25);
            });

            return shown;
        }
        catch
        {
            return false;
        }
    }

    public static string BuildToastXml(
        string savedImagePath,
        string previewImagePath,
        int width,
        int height,
        bool isTemporary,
        string bodyToken,
        string buttonToken)
    {
        string toastEditUri = SnippingToolLauncher.BuildScreenSketchEditUri(savedImagePath, bodyToken, isTemporary, "Toast");
        string buttonEditUri = SnippingToolLauncher.BuildScreenSketchEditUri(savedImagePath, buttonToken, isTemporary, "MarkUpButton");
        string folderPayload = $"action=folder&path={Uri.EscapeDataString(savedImagePath)}";

        string escapedToastEditUri = SecurityElement.Escape(toastEditUri) ?? string.Empty;
        string escapedButtonEditUri = SecurityElement.Escape(buttonEditUri) ?? string.Empty;
        string escapedFolder = SecurityElement.Escape(folderPayload) ?? string.Empty;
        string escapedHeroUri = SecurityElement.Escape(new Uri(Path.GetFullPath(previewImagePath)).AbsoluteUri) ?? string.Empty;

        return
            $"<toast launch=\"{escapedToastEditUri}\" activationType=\"protocol\">" +
            "<visual>" +
            "<binding template=\"ToastGeneric\">" +
            "<text>Screenshot copied to clipboard</text>" +
            $"<text>Select here to mark up and edit in Snipping Tool ({width} × {height} px)</text>" +
            $"<image placement=\"hero\" src=\"{escapedHeroUri}\" alt=\"Screenshot preview\"/>" +
            "</binding>" +
            "</visual>" +
            "<actions>" +
            $"<action content=\"Edit in Snipping Tool\" activationType=\"protocol\" arguments=\"{escapedButtonEditUri}\"/>" +
            $"<action content=\"Open Folder\" activationType=\"foreground\" arguments=\"{escapedFolder}\"/>" +
            "</actions>" +
            "</toast>";
    }

    public static string BuildHeroPreviewPng(Bitmap src)
    {
        Directory.CreateDirectory(ToastPreviewsDirectory);
        string previewPath = Path.Combine(
            ToastPreviewsDirectory,
            $"Preview_{DateTime.Now:yyyyMMdd_HHmmss_fff}.png");

        using var canvas = new Bitmap(HeroWidth, HeroHeight, PixelFormat.Format24bppRgb);
        using (Graphics g = Graphics.FromImage(canvas))
        {
            g.Clear(Color.FromArgb(20, 20, 23));
            g.InterpolationMode = InterpolationMode.HighQualityBicubic;
            g.SmoothingMode = SmoothingMode.HighQuality;
            g.PixelOffsetMode = PixelOffsetMode.HighQuality;

            float aspect = (float)src.Width / Math.Max(1, src.Height);
            if (aspect is >= 1.35f and <= 2.75f && src.Width >= 260 && src.Height >= 130)
            {
                // Crop-to-fill nicely anchored slightly toward top-center.
                float scale = Math.Max((float)HeroWidth / src.Width, (float)HeroHeight / src.Height);
                int sw = (int)Math.Round(src.Width * scale);
                int sh = (int)Math.Round(src.Height * scale);
                int dx = (HeroWidth - sw) / 2;
                int dy = (HeroHeight - sh) / 3;
                g.DrawImage(src, dx, dy, sw, sh);
            }
            else
            {
                // Fit proportionally centered on #141417 charcoal backdrop.
                float scale = Math.Min(2.0f, Math.Min((HeroWidth - 16f) / src.Width, (HeroHeight - 16f) / src.Height));
                int sw = Math.Max(1, (int)Math.Round(src.Width * scale));
                int sh = Math.Max(1, (int)Math.Round(src.Height * scale));
                int dx = (HeroWidth - sw) / 2;
                int dy = (HeroHeight - sh) / 2;
                g.DrawImage(src, dx, dy, sw, sh);

                using var framePen = new Pen(Color.FromArgb(46, 255, 255, 255), 1f);
                g.DrawRectangle(framePen, dx, dy, Math.Max(1, sw - 1), Math.Max(1, sh - 1));
            }
        }

        canvas.Save(previewPath, ImageFormat.Png);
        return previewPath;
    }

    public static (string Action, string? ImagePath) ParseToastArguments(string? invokedArgs)
    {
        string action = "edit";
        string? path = null;

        if (string.IsNullOrWhiteSpace(invokedArgs))
        {
            return (action, path);
        }

        string[] pairs = invokedArgs.Split('&', StringSplitOptions.RemoveEmptyEntries);
        foreach (string pair in pairs)
        {
            int idx = pair.IndexOf('=');
            if (idx <= 0) continue;

            string key = pair[..idx];
            string val = Uri.UnescapeDataString(pair[(idx + 1)..]);

            if (string.Equals(key, "action", StringComparison.OrdinalIgnoreCase))
            {
                action = val;
            }
            else if (string.Equals(key, "path", StringComparison.OrdinalIgnoreCase))
            {
                path = val;
            }
        }

        return (action, path);
    }

    /// <summary>
    /// Diagnostic verification for Toast XML loading, ToastNotification creation, ToastNotifier, and COM callback loopback.
    /// </summary>
    public static void VerifyToastXmlAndComLoopback()
    {
        using var sampleBmp = new Bitmap(320, 180, PixelFormat.Format24bppRgb);
        using (Graphics g = Graphics.FromImage(sampleBmp))
        {
            g.Clear(Color.FromArgb(30, 41, 59));
        }

        string previewPath = BuildHeroPreviewPng(sampleBmp);
        try
        {
            string xml = BuildToastXml(
                @"C:\Test\Snip.png",
                previewPath,
                320,
                180,
                isTemporary: false,
                "11111111-1111-1111-1111-111111111111",
                "22222222-2222-2222-2222-222222222222");
            if (!DispatchToastXml(xml, showNotification: false))
            {
                throw new InvalidOperationException("WinRT XmlDocument / ToastNotifier pipeline returned false.");
            }
        }
        finally
        {
            if (File.Exists(previewPath))
            {
                File.Delete(previewPath);
            }
        }

        // Verify INotificationActivationCallback loopback via CoRegisterClassObject + CoCreateInstance.
        string? receivedArgs = null;
        _activationObserver = args => receivedArgs = args;
        bool startedFresh = false;
        lock (ServerLock)
        {
            startedFresh = _registrationCookie == 0;
        }

        try
        {
            if (startedFresh)
            {
                StartActivatorServer();
            }

            Guid clsid = WindowsToastRegistrar.ToastActivatorClsid;
            Guid iidCb = IidNotificationCallback;
            int hr = CoCreateInstance(ref clsid, IntPtr.Zero, CLSCTX_LOCAL_SERVER, ref iidCb, out IntPtr pCb);
            if (hr != S_OK || pCb == IntPtr.Zero)
            {
                throw new InvalidOperationException($"CoCreateInstance(ToastActivatorClsid) failed: 0x{hr:X8}");
            }

            try
            {
                var cb = (INotificationActivationCallback)Marshal.GetObjectForIUnknown(pCb);
                cb.Activate(WindowsToastRegistrar.AppUserModelId, "action=folder&path=C%3A%5CTest%5CSnip.png", IntPtr.Zero, 0);

                (string folderAct, string? folderPath) = ParseToastArguments(receivedArgs);
                if (!string.Equals(folderAct, "folder", StringComparison.Ordinal) ||
                    !string.Equals(folderPath, @"C:\Test\Snip.png", StringComparison.Ordinal))
                {
                    throw new InvalidOperationException($"COM callback folder payload mismatch: action={folderAct}, path={folderPath}");
                }

                cb.Activate(WindowsToastRegistrar.AppUserModelId, "action=edit&path=C%3A%5CTest%5CSnip.png", IntPtr.Zero, 0);
            }
            finally
            {
                Marshal.Release(pCb);
            }

            (string act, string? parsedPath) = ParseToastArguments(receivedArgs);
            if (!string.Equals(act, "edit", StringComparison.Ordinal) ||
                !string.Equals(parsedPath, @"C:\Test\Snip.png", StringComparison.Ordinal))
            {
                throw new InvalidOperationException($"COM callback payload mismatch: action={act}, path={parsedPath}");
            }
        }
        finally
        {
            _activationObserver = null;
            if (startedFresh)
            {
                StopActivatorServer();
            }
        }
    }

    private static void HandleToastArguments(string? invokedArgs)
    {
        (string action, string? path) = ParseToastArguments(invokedArgs);
        if (string.Equals(action, "folder", StringComparison.OrdinalIgnoreCase))
        {
            SnippingToolLauncher.OpenInFolder(path);
            return;
        }

        SnippingToolLauncher.OpenInEditor(path);
    }

    private static bool DispatchToastXml(string xml, bool showNotification)
    {
        IntPtr hsXmlClass = MakeHString("Windows.Data.Xml.Dom.XmlDocument");
        IntPtr hsXmlPayload = MakeHString(xml);
        IntPtr hsToastClass = MakeHString("Windows.UI.Notifications.ToastNotification");
        IntPtr hsMgrClass = MakeHString("Windows.UI.Notifications.ToastNotificationManager");
        IntPtr hsAumid = MakeHString(WindowsToastRegistrar.AppUserModelId);

        IntPtr xmlInspectable = IntPtr.Zero;
        IntPtr xmlDoc = IntPtr.Zero;
        IntPtr xmlIo = IntPtr.Zero;
        IntPtr toastFactory = IntPtr.Zero;
        IntPtr toastNotification = IntPtr.Zero;
        IntPtr mgrStatics = IntPtr.Zero;
        IntPtr notifierInspectable = IntPtr.Zero;
        IntPtr notifier = IntPtr.Zero;

        try
        {
            if (RoActivateInstance(hsXmlClass, out xmlInspectable) != S_OK || xmlInspectable == IntPtr.Zero)
            {
                return false;
            }

            var qiXml = GetVtbl<QueryInterfaceDelegate>(xmlInspectable, 0);
            Guid iidDoc = IidXmlDocument;
            Guid iidIo = IidXmlDocumentIo;
            if (qiXml(xmlInspectable, ref iidDoc, out xmlDoc) != S_OK ||
                qiXml(xmlInspectable, ref iidIo, out xmlIo) != S_OK)
            {
                return false;
            }

            var loadXml = GetVtbl<LoadXmlDelegate>(xmlIo, 6);
            if (loadXml(xmlIo, hsXmlPayload) != S_OK)
            {
                return false;
            }

            Guid iidToastFactory = IidToastNotificationFactory;
            if (RoGetActivationFactory(hsToastClass, ref iidToastFactory, out toastFactory) != S_OK || toastFactory == IntPtr.Zero)
            {
                return false;
            }

            var createToast = GetVtbl<CreateToastNotificationDelegate>(toastFactory, 6);
            if (createToast(toastFactory, xmlDoc, out toastNotification) != S_OK || toastNotification == IntPtr.Zero)
            {
                return false;
            }

            Guid iidMgr = IidToastNotificationManagerStatics;
            if (RoGetActivationFactory(hsMgrClass, ref iidMgr, out mgrStatics) != S_OK || mgrStatics == IntPtr.Zero)
            {
                return false;
            }

            var createNotifierWithId = GetVtbl<CreateToastNotifierWithIdDelegate>(mgrStatics, 7);
            if (createNotifierWithId(mgrStatics, hsAumid, out notifierInspectable) != S_OK || notifierInspectable == IntPtr.Zero)
            {
                return false;
            }

            var qiNotifier = GetVtbl<QueryInterfaceDelegate>(notifierInspectable, 0);
            Guid iidNotifier = IidToastNotifier;
            if (qiNotifier(notifierInspectable, ref iidNotifier, out notifier) != S_OK || notifier == IntPtr.Zero)
            {
                return false;
            }

            if (showNotification)
            {
                var getSetting = GetVtbl<ToastNotifierGetSettingDelegate>(notifier, 8);
                if (getSetting(notifier, out int setting) == S_OK && setting != 0)
                {
                    // OS notifications disabled for this app (1=DisabledForApplication, 2=DisabledForUser, etc.)
                    return false;
                }

                var show = GetVtbl<ToastNotifierShowDelegate>(notifier, 6);
                return show(notifier, toastNotification) == S_OK;
            }

            return true;
        }
        finally
        {
            if (notifier != IntPtr.Zero) Marshal.Release(notifier);
            if (notifierInspectable != IntPtr.Zero) Marshal.Release(notifierInspectable);
            if (mgrStatics != IntPtr.Zero) Marshal.Release(mgrStatics);
            if (toastNotification != IntPtr.Zero) Marshal.Release(toastNotification);
            if (toastFactory != IntPtr.Zero) Marshal.Release(toastFactory);
            if (xmlIo != IntPtr.Zero) Marshal.Release(xmlIo);
            if (xmlDoc != IntPtr.Zero) Marshal.Release(xmlDoc);
            if (xmlInspectable != IntPtr.Zero) Marshal.Release(xmlInspectable);

            WindowsDeleteString(hsAumid);
            WindowsDeleteString(hsMgrClass);
            WindowsDeleteString(hsToastClass);
            WindowsDeleteString(hsXmlPayload);
            WindowsDeleteString(hsXmlClass);
        }
    }

    private static IntPtr MakeHString(string s)
    {
        Marshal.ThrowExceptionForHR(WindowsCreateString(s, (uint)s.Length, out IntPtr hs));
        return hs;
    }

    private static T GetVtbl<T>(IntPtr comPtr, int slotIndex) where T : Delegate
    {
        IntPtr vtbl = Marshal.ReadIntPtr(comPtr);
        IntPtr fnPtr = Marshal.ReadIntPtr(vtbl, slotIndex * IntPtr.Size);
        return Marshal.GetDelegateForFunctionPointer<T>(fnPtr);
    }

    private static void PruneDirectory(string dir, int keepCount)
    {
        try
        {
            if (!Directory.Exists(dir)) return;

            var files = new DirectoryInfo(dir)
                .GetFiles("*.png")
                .OrderByDescending(f => f.CreationTimeUtc)
                .Skip(keepCount);

            foreach (FileInfo file in files)
            {
                try { file.Delete(); } catch { /* ignore locked files */ }
            }
        }
        catch
        {
            // Ignore cleanup errors.
        }
    }
}
