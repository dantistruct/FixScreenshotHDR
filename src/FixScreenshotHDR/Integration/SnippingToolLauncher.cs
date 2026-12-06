using System.Diagnostics;
using System.Runtime.InteropServices;
using FixScreenshotHDR.Config;

namespace FixScreenshotHDR.Integration;

public static class SnippingToolLauncher
{
    public const string ScreenSketchAumid = "Microsoft.ScreenSketch_8wekyb3d8bbwe!App";

    private static readonly Guid IidStorageFileStatics = new("5984C710-DAF2-43C8-8BB4-A4D3EACFD03F");
    private static readonly Guid IidAsyncInfo = new("00000036-0000-0000-C000-000000000046");
    private static readonly Guid IidSharedStorageAccessManagerStatics = new("C6132ADA-34B1-4849-BD5F-D09FEE3158C5");

    private const int ASFW_ANY = -1;
    private const int S_OK = 0;

    private static readonly object OpenLock = new();
    private static string? _lastOpenedPath;
    private static long _lastOpenedTick64;

    [DllImport("user32.dll")]
    private static extern bool AllowSetForegroundWindow(int dwProcessId);

    [DllImport("combase.dll", PreserveSig = true)]
    private static extern int WindowsCreateString(
        [MarshalAs(UnmanagedType.LPWStr)] string sourceString,
        uint length,
        out IntPtr hstring);

    [DllImport("combase.dll", PreserveSig = true)]
    private static extern int WindowsDeleteString(IntPtr hstring);

    [DllImport("combase.dll", PreserveSig = true)]
    private static extern IntPtr WindowsGetStringRawBuffer(IntPtr hstring, out uint length);

    [DllImport("combase.dll", PreserveSig = true)]
    private static extern int RoGetActivationFactory(IntPtr activatableClassId, ref Guid iid, out IntPtr factory);

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate int QueryInterfaceDelegate(IntPtr thisPtr, ref Guid riid, out IntPtr ppv);

    // IStorageFileStatics: slot 6 = GetFileFromPathAsync(HSTRING path, out IAsyncOperation<StorageFile>*)
    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate int GetFileFromPathAsyncDelegate(IntPtr factory, IntPtr pathHs, out IntPtr asyncOp);

    // IAsyncInfo: slot 7 = get_Status(out int status) (0=Started, 1=Completed, 2=Canceled, 3=Error)
    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate int GetAsyncStatusDelegate(IntPtr asyncInfo, out int status);

    // IAsyncInfo: slot 8 = get_ErrorCode(out int errorCode)
    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate int GetAsyncErrorCodeDelegate(IntPtr asyncInfo, out int errorCode);

    // IAsyncOperation<StorageFile>: slot 8 = GetResults(out IStorageFile*)
    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate int GetStorageFileResultsDelegate(IntPtr asyncOp, out IntPtr storageFile);

    // ISharedStorageAccessManagerStatics: slot 6 = AddFile(IStorageFile*, out HSTRING token), slot 8 = RemoveFile(HSTRING token)
    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate int AddFileDelegate(IntPtr factory, IntPtr storageFile, out IntPtr tokenHs);

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate int RemoveFileDelegate(IntPtr factory, IntPtr tokenHs);

    /// <summary>
    /// Creates one or more SharedStorageAccessManager tokens for the given image file on an MTA thread.
    /// </summary>
    public static string[] CreateSharedAccessTokens(string imagePath, int count)
    {
        if (count <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(count));
        }

        string fullPath = Path.GetFullPath(imagePath);
        if (!File.Exists(fullPath))
        {
            throw new FileNotFoundException("Screenshot file not found.", fullPath);
        }

        // Execute WinRT async operations on a ThreadPool MTA thread so IAsyncInfo polling never deadlocks an STA thread.
        return Task.Run(() => CreateSharedAccessTokensCore(fullPath, count)).GetAwaiter().GetResult();
    }

    public static void RevokeSharedAccessToken(string token)
    {
        if (string.IsNullOrWhiteSpace(token))
        {
            return;
        }

        Task.Run(() =>
        {
            IntPtr hsSsam = MakeHString("Windows.ApplicationModel.DataTransfer.SharedStorageAccessManager");
            IntPtr hsToken = MakeHString(token);
            IntPtr ssamFactory = IntPtr.Zero;
            try
            {
                Guid iidSsam = IidSharedStorageAccessManagerStatics;
                if (RoGetActivationFactory(hsSsam, ref iidSsam, out ssamFactory) == S_OK && ssamFactory != IntPtr.Zero)
                {
                    var removeFile = GetVtbl<RemoveFileDelegate>(ssamFactory, 8);
                    removeFile(ssamFactory, hsToken);
                }
            }
            finally
            {
                if (ssamFactory != IntPtr.Zero) Marshal.Release(ssamFactory);
                WindowsDeleteString(hsToken);
                WindowsDeleteString(hsSsam);
            }
        }).GetAwaiter().GetResult();
    }

    public static string BuildScreenSketchEditUri(
        string imagePath,
        string sharedAccessToken,
        bool isTemporary,
        string source = "Toast")
    {
        string fullPath = Path.GetFullPath(imagePath);
        return $"ms-screensketch:edit?sharedAccessToken={Uri.EscapeDataString(sharedAccessToken)}" +
               $"&filePath={Uri.EscapeDataString(fullPath)}" +
               $"&isTemporary={(isTemporary ? "true" : "false")}" +
               $"&saved={(isTemporary ? "false" : "true")}" +
               $"&source={Uri.EscapeDataString(source)}";
    }

    public static bool OpenInEditor(string? imagePath, bool isTemporary = false)
    {
        if (string.IsNullOrWhiteSpace(imagePath) || !File.Exists(imagePath))
        {
            return false;
        }

        string fullPath = Path.GetFullPath(imagePath);

        lock (OpenLock)
        {
            long now = Environment.TickCount64;
            if (string.Equals(_lastOpenedPath, fullPath, StringComparison.OrdinalIgnoreCase) &&
                now - _lastOpenedTick64 < 750)
            {
                return true;
            }
            _lastOpenedPath = fullPath;
            _lastOpenedTick64 = now;
        }

        try
        {
            AllowSetForegroundWindow(ASFW_ANY);
            string[] tokens = CreateSharedAccessTokens(fullPath, 1);
            string editUri = BuildScreenSketchEditUri(fullPath, tokens[0], isTemporary, "Toast");

            Process.Start(new ProcessStartInfo
            {
                FileName = editUri,
                UseShellExecute = true
            });
            return true;
        }
        catch
        {
            // Only fall back to mspaint if ms-screensketch protocol is unavailable; never pass bare paths to SnippingTool.exe.
            try
            {
                Process.Start(new ProcessStartInfo
                {
                    FileName = "mspaint.exe",
                    Arguments = $"\"{fullPath}\"",
                    UseShellExecute = true
                });
                return true;
            }
            catch
            {
                return false;
            }
        }
    }

    public static void OpenInFolder(string? imagePath)
    {
        try
        {
            if (!string.IsNullOrWhiteSpace(imagePath) && File.Exists(imagePath))
            {
                string fullPath = Path.GetFullPath(imagePath);
                Process.Start(new ProcessStartInfo
                {
                    FileName = "explorer.exe",
                    Arguments = $"/select,\"{fullPath}\"",
                    UseShellExecute = true
                });
                return;
            }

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

    /// <summary>
    /// Verifies WinRT StorageFile + SharedStorageAccessManager token creation and ms-screensketch:edit URI generation.
    /// </summary>
    public static void VerifyBinding()
    {
        string tempPng = Path.Combine(Path.GetTempPath(), $"FixScreenshotHDR_verify_{Guid.NewGuid():N}.png");
        File.WriteAllBytes(tempPng, new byte[] { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A });

        try
        {
            string[] tokens = CreateSharedAccessTokens(tempPng, 1);
            if (tokens.Length != 1 || string.IsNullOrWhiteSpace(tokens[0]))
            {
                throw new InvalidOperationException("SharedStorageAccessManager.AddFile returned an empty token.");
            }

            try
            {
                string uri = BuildScreenSketchEditUri(tempPng, tokens[0], isTemporary: false, source: "Toast");
                if (!uri.StartsWith("ms-screensketch:edit?sharedAccessToken=", StringComparison.Ordinal) ||
                    !uri.Contains("&filePath=", StringComparison.Ordinal))
                {
                    throw new InvalidOperationException($"Generated ms-screensketch URI is malformed: {uri}");
                }
            }
            finally
            {
                RevokeSharedAccessToken(tokens[0]);
            }
        }
        finally
        {
            if (File.Exists(tempPng))
            {
                File.Delete(tempPng);
            }
        }
    }

    private static string[] CreateSharedAccessTokensCore(string fullPath, int count)
    {
        IntPtr hsSfClass = MakeHString("Windows.Storage.StorageFile");
        IntPtr hsPath = MakeHString(fullPath);
        IntPtr hsSsamClass = MakeHString("Windows.ApplicationModel.DataTransfer.SharedStorageAccessManager");

        IntPtr sfFactory = IntPtr.Zero;
        IntPtr asyncOp = IntPtr.Zero;
        IntPtr asyncInfo = IntPtr.Zero;
        IntPtr storageFile = IntPtr.Zero;
        IntPtr ssamFactory = IntPtr.Zero;

        try
        {
            Guid iidSf = IidStorageFileStatics;
            int hrSf = RoGetActivationFactory(hsSfClass, ref iidSf, out sfFactory);
            if (hrSf != S_OK || sfFactory == IntPtr.Zero)
            {
                throw new InvalidOperationException($"RoGetActivationFactory(StorageFile) failed: 0x{hrSf:X8}");
            }

            var getFileAsync = GetVtbl<GetFileFromPathAsyncDelegate>(sfFactory, 6);
            int hrAsync = getFileAsync(sfFactory, hsPath, out asyncOp);
            if (hrAsync != S_OK || asyncOp == IntPtr.Zero)
            {
                throw new InvalidOperationException($"StorageFile.GetFileFromPathAsync failed: 0x{hrAsync:X8}");
            }

            var qiOp = GetVtbl<QueryInterfaceDelegate>(asyncOp, 0);
            Guid iidAsync = IidAsyncInfo;
            int hrQi = qiOp(asyncOp, ref iidAsync, out asyncInfo);
            if (hrQi != S_OK || asyncInfo == IntPtr.Zero)
            {
                throw new InvalidOperationException($"QI(IAsyncInfo) failed: 0x{hrQi:X8}");
            }

            var getStatus = GetVtbl<GetAsyncStatusDelegate>(asyncInfo, 7);
            var getErrorCode = GetVtbl<GetAsyncErrorCodeDelegate>(asyncInfo, 8);
            int status = 0;
            for (int i = 0; i < 600; i++)
            {
                int hrStat = getStatus(asyncInfo, out status);
                if (hrStat != S_OK)
                {
                    throw new InvalidOperationException($"IAsyncInfo.get_Status failed: 0x{hrStat:X8}");
                }

                if (status != 0) // Not Started
                {
                    break;
                }

                Thread.Sleep(5);
            }

            if (status != 1) // Completed
            {
                getErrorCode(asyncInfo, out int asyncErr);
                throw new InvalidOperationException($"StorageFile.GetFileFromPathAsync did not complete (status={status}, error=0x{asyncErr:X8}).");
            }

            var getResults = GetVtbl<GetStorageFileResultsDelegate>(asyncOp, 8);
            int hrRes = getResults(asyncOp, out storageFile);
            if (hrRes != S_OK || storageFile == IntPtr.Zero)
            {
                throw new InvalidOperationException($"IAsyncOperation<StorageFile>.GetResults failed: 0x{hrRes:X8}");
            }

            Guid iidSsam = IidSharedStorageAccessManagerStatics;
            int hrSsam = RoGetActivationFactory(hsSsamClass, ref iidSsam, out ssamFactory);
            if (hrSsam != S_OK || ssamFactory == IntPtr.Zero)
            {
                throw new InvalidOperationException($"RoGetActivationFactory(SharedStorageAccessManager) failed: 0x{hrSsam:X8}");
            }

            var addFile = GetVtbl<AddFileDelegate>(ssamFactory, 6);
            string[] tokens = new string[count];
            for (int i = 0; i < count; i++)
            {
                int hrAdd = addFile(ssamFactory, storageFile, out IntPtr tokenHs);
                if (hrAdd != S_OK || tokenHs == IntPtr.Zero)
                {
                    throw new InvalidOperationException($"SharedStorageAccessManager.AddFile failed: 0x{hrAdd:X8}");
                }

                try
                {
                    tokens[i] = HStringToManaged(tokenHs);
                }
                finally
                {
                    WindowsDeleteString(tokenHs);
                }
            }

            return tokens;
        }
        finally
        {
            if (ssamFactory != IntPtr.Zero) Marshal.Release(ssamFactory);
            if (storageFile != IntPtr.Zero) Marshal.Release(storageFile);
            if (asyncInfo != IntPtr.Zero) Marshal.Release(asyncInfo);
            if (asyncOp != IntPtr.Zero) Marshal.Release(asyncOp);
            if (sfFactory != IntPtr.Zero) Marshal.Release(sfFactory);

            WindowsDeleteString(hsSsamClass);
            WindowsDeleteString(hsPath);
            WindowsDeleteString(hsSfClass);
        }
    }

    private static IntPtr MakeHString(string s)
    {
        Marshal.ThrowExceptionForHR(WindowsCreateString(s, (uint)s.Length, out IntPtr hs));
        return hs;
    }

    private static string HStringToManaged(IntPtr hs)
    {
        IntPtr buf = WindowsGetStringRawBuffer(hs, out uint len);
        return buf != IntPtr.Zero && len > 0 ? Marshal.PtrToStringUni(buf, (int)len) : string.Empty;
    }

    private static T GetVtbl<T>(IntPtr comPtr, int slotIndex) where T : Delegate
    {
        IntPtr vtbl = Marshal.ReadIntPtr(comPtr);
        IntPtr fnPtr = Marshal.ReadIntPtr(vtbl, slotIndex * IntPtr.Size);
        return Marshal.GetDelegateForFunctionPointer<T>(fnPtr);
    }
}
