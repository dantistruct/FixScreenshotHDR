using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using System.Text;
using FixScreenshotHDR.Config;
using FixScreenshotHDR.UI;
using Microsoft.Win32;

namespace FixScreenshotHDR.Notifications;

public static class WindowsToastRegistrar
{
    public const string AppUserModelId = "FixScreenshotHDR.DesktopApp";
    public static readonly Guid ToastActivatorClsid = new("D8E47C29-5A61-4F3B-9E82-71C4B5A03D19");

    private static readonly Guid AppUserModelPropertyFmtId = new("9F4C2855-9F79-4B39-A8D0-E1D42DE1D5F3");

    public static string AppIconPath => Path.Combine(AppSettings.SettingsDirectory, "app-icon.png");

    public static string ShortcutPath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
        @"Microsoft\Windows\Start Menu\Programs\FixScreenshotHDR.lnk");

    [StructLayout(LayoutKind.Sequential, Pack = 4)]
    private struct PROPERTYKEY
    {
        public Guid fmtid;
        public uint pid;
    }

    [StructLayout(LayoutKind.Explicit, Size = 24)]
    private struct PROPVARIANT
    {
        [FieldOffset(0)] public ushort vt;
        [FieldOffset(8)] public IntPtr ptrVal;
    }

    [ComImport, Guid("00021401-0000-0000-C000-000000000046")]
    private class CShellLink { }

    [ComImport, Guid("000214F9-0000-0000-C000-000000000046"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IShellLinkW
    {
        void GetPath([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder pszFile, int cchMaxPath, IntPtr pfd, uint fFlags);
        void GetIDList(out IntPtr ppidl);
        void SetIDList(IntPtr pidl);
        void GetDescription([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder pszName, int cchMaxName);
        void SetDescription([MarshalAs(UnmanagedType.LPWStr)] string pszName);
        void GetWorkingDirectory([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder pszDir, int cchMaxPath);
        void SetWorkingDirectory([MarshalAs(UnmanagedType.LPWStr)] string pszDir);
        void GetArguments([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder pszArgs, int cchMaxPath);
        void SetArguments([MarshalAs(UnmanagedType.LPWStr)] string pszArgs);
        void GetHotkey(out short pwHotkey);
        void SetHotkey(short wHotkey);
        void GetShowCmd(out int piShowCmd);
        void SetShowCmd(int iShowCmd);
        void GetIconLocation([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder pszIconPath, int cchIconPath, out int piIcon);
        void SetIconLocation([MarshalAs(UnmanagedType.LPWStr)] string pszIconPath, int iIconIndex);
        void SetRelativePath([MarshalAs(UnmanagedType.LPWStr)] string pszPathBuf, uint dwReserved);
        void Resolve(IntPtr hwnd, uint fFlags);
        void SetPath([MarshalAs(UnmanagedType.LPWStr)] string pszFile);
    }

    [ComImport, Guid("886D8EEB-8CF2-4446-8D02-CDBA1DBDCF99"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IPropertyStore
    {
        [PreserveSig] int GetCount(out uint cProps);
        [PreserveSig] int GetAt(uint iProp, out PROPERTYKEY pkey);
        [PreserveSig] int GetValue(ref PROPERTYKEY key, out PROPVARIANT pv);
        [PreserveSig] int SetValue(ref PROPERTYKEY key, ref PROPVARIANT propvar);
        [PreserveSig] int Commit();
    }

    [ComImport, Guid("0000010b-0000-0000-C000-000000000046"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IPersistFile
    {
        void GetClassID(out Guid pClassID);
        [PreserveSig] int IsDirty();
        void Load([MarshalAs(UnmanagedType.LPWStr)] string pszFileName, uint dwMode);
        void Save([MarshalAs(UnmanagedType.LPWStr)] string pszFileName, [MarshalAs(UnmanagedType.Bool)] bool fRemember);
        void SaveCompleted([MarshalAs(UnmanagedType.LPWStr)] string pszFileName);
        void GetCurFile([MarshalAs(UnmanagedType.LPWStr)] out string ppszFileName);
    }

    [DllImport("ole32.dll")]
    private static extern int PropVariantClear(ref PROPVARIANT pvar);

    /// <summary>
    /// Ensures AppUserModelId, ToastActivatorCLSID LocalServer32, PNG app icon, and Start Menu shortcut are registered.
    /// </summary>
    public static void EnsureRegistered()
    {
        string exePath = Environment.ProcessPath
            ?? throw new InvalidOperationException("Unable to determine process executable path.");

        EnsureAppIconPng();
        RegisterRegistryEntries(exePath);
        EnsureStartMenuShortcut(exePath);
    }

    private static void EnsureAppIconPng()
    {
        Directory.CreateDirectory(AppSettings.SettingsDirectory);
        using Bitmap bmp = ThemePalette.CreateBrandLogoBitmap(64, active: true);
        bmp.Save(AppIconPath, ImageFormat.Png);
    }

    private static void RegisterRegistryEntries(string exePath)
    {
        string clsidBraced = ToastActivatorClsid.ToString("B").ToUpperInvariant();

        using (RegistryKey? aumidKey = Registry.CurrentUser.CreateSubKey($@"Software\Classes\AppUserModelId\{AppUserModelId}"))
        {
            aumidKey?.SetValue("DisplayName", "FixScreenshotHDR", RegistryValueKind.String);
            aumidKey?.SetValue("IconUri", AppIconPath, RegistryValueKind.String);
            aumidKey?.SetValue("IconBackgroundColor", "FF1A1A1D", RegistryValueKind.String);
            aumidKey?.SetValue("CustomActivator", clsidBraced, RegistryValueKind.String);
        }

        using (RegistryKey? clsidKey = Registry.CurrentUser.CreateSubKey($@"Software\Classes\CLSID\{clsidBraced}\LocalServer32"))
        {
            clsidKey?.SetValue(null, $"\"{exePath}\" --ToastActivated", RegistryValueKind.String);
        }
    }

    private static void EnsureStartMenuShortcut(string exePath)
    {
        string shortcutDir = Path.GetDirectoryName(ShortcutPath)!;
        Directory.CreateDirectory(shortcutDir);

        var shellLink = (IShellLinkW)new CShellLink();
        try
        {
            shellLink.SetPath(exePath);
            shellLink.SetWorkingDirectory(Path.GetDirectoryName(exePath) ?? string.Empty);
            shellLink.SetDescription("FixScreenshotHDR - HDR Screenshot Color Fix");
            shellLink.SetIconLocation(exePath, 0);

            var store = (IPropertyStore)shellLink;
            var pkeyClsid = new PROPERTYKEY { fmtid = AppUserModelPropertyFmtId, pid = 26 };
            var pkeyAumid = new PROPERTYKEY { fmtid = AppUserModelPropertyFmtId, pid = 5 };

            // Set ToastActivatorCLSID first, then AppUserModel.ID.
            IntPtr pGuid = Marshal.AllocCoTaskMem(16);
            Marshal.Copy(ToastActivatorClsid.ToByteArray(), 0, pGuid, 16);
            var pvClsid = new PROPVARIANT { vt = 72 /* VT_CLSID */, ptrVal = pGuid };
            Marshal.ThrowExceptionForHR(store.SetValue(ref pkeyClsid, ref pvClsid));
            PropVariantClear(ref pvClsid);

            var pvAumid = new PROPVARIANT
            {
                vt = 31 /* VT_LPWSTR */,
                ptrVal = Marshal.StringToCoTaskMemUni(AppUserModelId)
            };
            Marshal.ThrowExceptionForHR(store.SetValue(ref pkeyAumid, ref pvAumid));
            PropVariantClear(ref pvAumid);

            Marshal.ThrowExceptionForHR(store.Commit());

            var persistFile = (IPersistFile)shellLink;
            persistFile.Save(ShortcutPath, true);
        }
        finally
        {
            if (Marshal.IsComObject(shellLink))
            {
                Marshal.ReleaseComObject(shellLink);
            }
        }
    }
}
