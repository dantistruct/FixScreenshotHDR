using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.Win32;

namespace FixScreenshotHDR.Config;

public enum ColorMode
{
    /// <summary>
    /// 1:1 SDR preservation by dividing scRGB linear values by the per-monitor SDRWhiteLevel multiplier.
    /// </summary>
    SdrExact,

    /// <summary>
    /// Preserves 1:1 SDR colors up to a 0.85 linear knee, with hue-preserving highlight compression above 0.85.
    /// </summary>
    HdrHighlightRollOff
}

public sealed class AppSettings
{
    private const string StartupRegistryKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string StartupValueName = "FixScreenshotHDR";

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        Converters = { new JsonStringEnumConverter() }
    };

    public ColorMode ColorMode { get; set; } = ColorMode.SdrExact;
    public bool IsEnabled { get; set; } = true;
    public bool OverrideWinShiftS { get; set; } = true;
    public bool OverridePrintScreen { get; set; } = true;
    public bool EnableBackupHotkeyCtrlShiftS { get; set; } = true;
    public bool AutoSaveToScreenshotsFolder { get; set; } = true;
    public bool ShowCaptureToast { get; set; } = true;
    public bool AutoOpenInSnippingTool { get; set; } = false;
    public bool FirstRunNotificationShown { get; set; } = false;

    public static string SettingsDirectory =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "FixScreenshotHDR");

    public static string SettingsFilePath => Path.Combine(SettingsDirectory, "settings.json");

    public static string GetScreenshotsFolder() =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyPictures), "Screenshots");

    public static string BuildScreenshotFilePath() =>
        Path.Combine(GetScreenshotsFolder(), $"Screenshot_{DateTime.Now:yyyy-MM-dd_HHmmss_fff}.png");

    public static string GetRecentCapturesFolder() =>
        Path.Combine(SettingsDirectory, "RecentCaptures");

    public static string BuildRecentTempCapturePath() =>
        Path.Combine(GetRecentCapturesFolder(), $"Screenshot_{DateTime.Now:yyyy-MM-dd_HHmmss_fff}.png");

    public static AppSettings Load() => LoadFrom(SettingsFilePath);

    public static AppSettings LoadFrom(string path)
    {
        try
        {
            if (File.Exists(path))
            {
                string json = File.ReadAllText(path);
                var loaded = JsonSerializer.Deserialize<AppSettings>(json, JsonOptions);
                if (loaded is not null)
                {
                    return loaded;
                }
            }
        }
        catch
        {
            // Fall back to defaults if config file is missing or malformed.
        }

        return new AppSettings();
    }

    public void Save() => SaveTo(SettingsFilePath);

    public void SaveTo(string path)
    {
        string? directory = Path.GetDirectoryName(path);
        if (!string.IsNullOrEmpty(directory))
        {
            Directory.CreateDirectory(directory);
        }

        string json = JsonSerializer.Serialize(this, JsonOptions);
        File.WriteAllText(path, json);
    }

    public static bool IsRunAtStartupEnabled()
    {
        try
        {
            using RegistryKey? key = Registry.CurrentUser.OpenSubKey(StartupRegistryKey, writable: false);
            return key?.GetValue(StartupValueName) is string val && !string.IsNullOrWhiteSpace(val);
        }
        catch
        {
            return false;
        }
    }

    public static void SetRunAtStartup(bool enabled)
    {
        using RegistryKey? key = Registry.CurrentUser.OpenSubKey(StartupRegistryKey, writable: true)
            ?? Registry.CurrentUser.CreateSubKey(StartupRegistryKey, writable: true);

        if (key is null)
        {
            return;
        }

        if (enabled)
        {
            string? exePath = Environment.ProcessPath;
            if (!string.IsNullOrWhiteSpace(exePath))
            {
                key.SetValue(StartupValueName, $"\"{exePath}\" --minimized", RegistryValueKind.String);
            }
        }
        else
        {
            key.DeleteValue(StartupValueName, throwOnMissingValue: false);
        }
    }
}
