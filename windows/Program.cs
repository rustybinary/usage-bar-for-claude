using System;
using System.IO;
using System.Threading;
using System.Windows.Forms;

namespace UsageBarForClaude;

// Usage Bar for Claude (Windows)
// An independent, unofficial tool; not affiliated with or endorsed by Anthropic.
// Shows the current 5-hour session and the weekly limit right in the taskbar, next to the clock.

internal static class Program
{
    [STAThread]
    private static void Main()
    {
        using var mutex = new Mutex(true, @"Local\UsageBarForClaude", out bool isFirstInstance);
        if (!isFirstInstance)
        {
            MessageBox.Show(
                "Usage Bar for Claude is already running.\n\nYou'll find it on the taskbar, left of the clock.",
                "Usage Bar for Claude", MessageBoxButtons.OK, MessageBoxIcon.Information);
            return;
        }

        Application.SetUnhandledExceptionMode(UnhandledExceptionMode.CatchException);
        Application.ThreadException += (_, e) => Log.Error(e.Exception);
        AppDomain.CurrentDomain.UnhandledException += (_, e) => Log.Error(e.ExceptionObject as Exception);

        Application.SetHighDpiMode(HighDpiMode.PerMonitorV2);
        Application.EnableVisualStyles();
        Application.SetCompatibleTextRenderingDefault(false);
        Application.Run(new TrayApp());
    }
}

/// <summary>Writes unexpected errors to %LOCALAPPDATA%\UsageBarForClaude\error.log.</summary>
internal static class Log
{
    public static void Error(Exception? ex)
    {
        if (ex == null) return;
        try
        {
            Directory.CreateDirectory(AppSettings.DataDir);
            File.AppendAllText(Path.Combine(AppSettings.DataDir, "error.log"),
                $"{DateTimeOffset.Now:u}  {ex}{Environment.NewLine}{Environment.NewLine}");
        }
        catch
        {
            // Nothing sensible to do if the log itself can't be written.
        }
    }
}
