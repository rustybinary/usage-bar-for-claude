using System;
using System.IO;
using System.Text.Json;
using Microsoft.Win32;

namespace UsageBarForClaude;

/// <summary>Constants you may want to change.</summary>
internal static class Config
{
    public const int RefreshSeconds = 30;           // seconds between automatic refreshes
    public const int SignedOutRefreshSeconds = 300; // slower checks while signed out

    // Colour bands, by the rounded percentage shown:
    // green up to 50, yellow 51-75, orange 76-90, red 91-100.
    public const int GreenUpTo = 50;
    public const int YellowUpTo = 75;
    public const int OrangeUpTo = 90;

    /// Any page on claude.ai works as an "anchor": the usage request has to be made
    /// from that origin so the sign-in cookies are sent with it.
    public static readonly Uri AnchorUrl = new("https://claude.ai/robots.txt");
    public static readonly Uri LoginUrl = new("https://claude.ai/login");
    public const string UsagePageUrl = "https://claude.ai/settings/usage";
}

/// <summary>Small settings file in %LOCALAPPDATA%\UsageBarForClaude.</summary>
internal sealed class AppSettings
{
    public string OrgId { get; set; } = "";
    public bool HasSignedIn { get; set; }

    /// Where the widget sits: its right edge's distance from the taskbar's right edge,
    /// at 100% scaling. Null means the default spot, just left of the notification area.
    public int? WidgetOffset { get; set; }

    /// Position of the floating widget, used only when the taskbar can't host it.
    public int? FloatX { get; set; }
    public int? FloatY { get; set; }

    public static string DataDir =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "UsageBarForClaude");

    public static string WebViewDataDir => Path.Combine(DataDir, "WebView2");

    private static string FilePath => Path.Combine(DataDir, "settings.json");

    public static AppSettings Load()
    {
        try
        {
            if (File.Exists(FilePath))
                return JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(FilePath)) ?? new AppSettings();
        }
        catch (Exception ex)
        {
            Log.Error(ex);
        }
        return new AppSettings();
    }

    public void Save()
    {
        try
        {
            Directory.CreateDirectory(DataDir);
            File.WriteAllText(FilePath, JsonSerializer.Serialize(this, new JsonSerializerOptions { WriteIndented = true }));
        }
        catch (Exception ex)
        {
            Log.Error(ex);
        }
    }
}

/// <summary>"Start with Windows": a value under HKCU\...\Run pointing at this exe.</summary>
internal static class Startup
{
    private const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string ValueName = "UsageBarForClaude";

    private static string? ExePath => Environment.ProcessPath;

    public static bool IsEnabled
    {
        get
        {
            try
            {
                using var key = Registry.CurrentUser.OpenSubKey(RunKey);
                return key?.GetValue(ValueName) is string value && ExePath != null &&
                       string.Equals(value.Trim('"'), ExePath, StringComparison.OrdinalIgnoreCase);
            }
            catch
            {
                return false;
            }
        }
    }

    public static void Set(bool enabled)
    {
        using var key = Registry.CurrentUser.CreateSubKey(RunKey);
        if (enabled && ExePath != null)
            key.SetValue(ValueName, $"\"{ExePath}\"");
        else
            key.DeleteValue(ValueName, false);
    }
}
