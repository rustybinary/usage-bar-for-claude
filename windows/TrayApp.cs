using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using Microsoft.Web.WebView2.Core;
using Microsoft.Win32;

namespace UsageBarForClaude;

/// <summary>
/// Runs the app: keeps the taskbar widget and the usage panel up to date, refreshes
/// every 30 seconds, and handles signing in and out.
/// (The class keeps its original name from the first, tray-icon version.)
/// </summary>
internal sealed class TrayApp : ApplicationContext
{
    private readonly BrowserForm browser = new();
    private readonly SynchronizationContext ui;
    private readonly AppSettings settings = AppSettings.Load();
    private readonly TaskbarWidget widget;
    private readonly UsagePanel panel = new();
    private readonly ContextMenuStrip menu = new() { ShowImageMargin = false, ShowCheckMargin = true };
    private readonly System.Windows.Forms.Timer refreshTimer = new() { Interval = Config.RefreshSeconds * 1000 };
    private readonly System.Windows.Forms.Timer loginTimer = new() { Interval = 2000 };

    private List<UsageWindow> windows = new();
    private DateTimeOffset? lastUpdated;
    private DateTimeOffset? lastAttempt;
    private string? lastError;
    private bool ready, busy, signedOut, loginMode, loginProbeBusy, didAutoPrompt, quitting;

    public TrayApp()
    {
        // Creating the browser form above installed the Windows Forms synchronization context.
        ui = SynchronizationContext.Current ?? new WindowsFormsSynchronizationContext();

        widget = new TaskbarWidget(settings);
        widget.Clicked += (_, _) => OnWidgetClicked();
        widget.RightClicked += (_, _) => ShowMenu(Cursor.Position);

        panel.RefreshRequested += (_, _) => _ = RefreshAsync();
        panel.SignInRequested += (_, _) =>
        {
            panel.HidePanel();
            ShowLogin();
        };
        panel.UsagePageRequested += (_, _) => OpenUrl(Config.UsagePageUrl);
        panel.SettingsRequested += (_, point) => ShowMenu(point);

        menu.Opening += (_, e) =>
        {
            BuildMenu();
            e.Cancel = false;
        };

        browser.LoginWindowClosed += (_, _) =>
        {
            EndLoginMode();
            _ = RefreshAsync();
        };
        refreshTimer.Tick += (_, _) => Tick();
        loginTimer.Tick += async (_, _) => await PollLoginAsync();

        SystemEvents.UserPreferenceChanged += OnUserPreferenceChanged;
        SystemEvents.PowerModeChanged += OnPowerModeChanged;

        widget.Start();
        Render();
        _ = StartAsync();
    }

    // MARK: Starting

    private async Task StartAsync()
    {
        try
        {
            await browser.InitAsync();
            ready = true;
        }
        catch (WebView2RuntimeNotFoundException)
        {
            lastError = "Microsoft Edge WebView2 Runtime is not installed";
            Render();
            DialogResult answer = MessageBox.Show(
                "Usage Bar for Claude needs the Microsoft Edge WebView2 Runtime, which is missing on this PC.\n\n" +
                "Open the download page now?", "Usage Bar for Claude", MessageBoxButtons.YesNo, MessageBoxIcon.Warning);
            if (answer == DialogResult.Yes) OpenUrl("https://developer.microsoft.com/microsoft-edge/webview2/");
            return;
        }
        catch (Exception ex)
        {
            Log.Error(ex);
            lastError = ex.Message;
            Render();
            return;
        }

        refreshTimer.Start();
        await RefreshAsync();
    }

    // MARK: Refreshing

    private void Tick()
    {
        if (signedOut && lastAttempt is DateTimeOffset last &&
            (DateTimeOffset.Now - last).TotalSeconds < Config.SignedOutRefreshSeconds - 1)
            return;
        _ = RefreshAsync();
    }

    private async Task RefreshAsync()
    {
        if (!ready || loginMode || busy || quitting) return;
        busy = true;
        lastAttempt = DateTimeOffset.Now;
        try
        {
            if (!browser.IsOnClaude || browser.NeedsReload)
            {
                browser.NeedsReload = false;
                if (!await browser.NavigateAndWaitAsync(Config.AnchorUrl))
                {
                    browser.NeedsReload = true;
                    lastError = "Couldn't reach claude.ai";
                    Render();
                    return;
                }
            }
            ProbeResult result = await browser.ProbeAsync(settings.OrgId);
            if (!loginMode) HandleProbe(result, fromLogin: false);
        }
        catch (Exception ex)
        {
            Log.Error(ex);
            lastError = ex.Message;
            Render();
        }
        finally
        {
            busy = false;
        }
    }

    private void HandleProbe(ProbeResult result, bool fromLogin)
    {
        string state = "error";
        string message = result.Failure ?? "Unexpected response from claude.ai";
        JsonDocument? doc = null;
        try
        {
            if (!string.IsNullOrEmpty(result.Json))
            {
                doc = JsonDocument.Parse(result.Json);
                JsonElement root = doc.RootElement;
                if (root.ValueKind == JsonValueKind.Object)
                {
                    if (root.TryGetProperty("state", out JsonElement s) && s.ValueKind == JsonValueKind.String)
                        state = s.GetString() ?? "error";
                    if (root.TryGetProperty("message", out JsonElement m) && m.ValueKind == JsonValueKind.String)
                        message = m.GetString() ?? message;
                }
            }
        }
        catch (JsonException)
        {
            state = "error";
        }

        try
        {
            if (fromLogin)
            {
                // While the sign-in window is open, only success matters.
                if (state == "ok" && doc != null)
                {
                    FinishLogin();
                    ApplyUsage(doc.RootElement);
                }
                return;
            }

            switch (state)
            {
                case "ok" when doc != null:
                    ApplyUsage(doc.RootElement);
                    break;
                case "signedOut":
                    signedOut = true;
                    windows = new List<UsageWindow>();
                    lastError = null;
                    browser.NeedsReload = true;
                    Render();
                    if (!didAutoPrompt && !settings.HasSignedIn)
                    {
                        didAutoPrompt = true;
                        ShowLogin();
                    }
                    break;
                default:
                    lastError = message;
                    Render();
                    break;
            }
        }
        finally
        {
            doc?.Dispose();
        }
    }

    private void ApplyUsage(JsonElement root)
    {
        List<UsageWindow> parsed = root.TryGetProperty("usage", out JsonElement usage)
            ? Usage.Parse(usage)
            : new List<UsageWindow>();
        if (parsed.Count == 0)
        {
            lastError = "No usage figures in the response (its format may have changed)";
        }
        else
        {
            windows = parsed;
            lastError = null;
            lastUpdated = DateTimeOffset.Now;
        }

        bool changed = false;
        if (root.TryGetProperty("orgId", out JsonElement org) && org.ValueKind == JsonValueKind.String &&
            org.GetString() is string id && id.Length > 0 && id != settings.OrgId)
        {
            settings.OrgId = id;
            changed = true;
        }
        if (!settings.HasSignedIn)
        {
            settings.HasSignedIn = true;
            changed = true;
        }
        if (changed) settings.Save();

        signedOut = false;
        Render();
    }

    // MARK: Widget and panel

    private void Render()
    {
        if (quitting) return;
        UsageWindow? session = windows.FirstOrDefault(w => w.Key == "five_hour");
        UsageWindow? week = windows.FirstOrDefault(w => w.Key == "seven_day");
        WidgetState state = windows.Count > 0 ? WidgetState.Ok
            : signedOut ? WidgetState.SignedOut
            : lastError != null ? WidgetState.Error
            : WidgetState.Loading;
        DateTimeOffset now = DateTimeOffset.Now;
        WidgetRow? Row(UsageWindow? w)
        {
            if (w == null) return null;
            PaceInfo pace = Usage.Pace(w, now);
            string reset = w.ResetsAt is DateTimeOffset r && r > now ? $"resets {Usage.ResetShort(r, now)}" : "";
            // The taskbar stays simple: %, bar with its time tick, reset time.
            // The pace forecast is shown in the panel, where there's room to call it an estimate.
            return new WidgetRow(w.Percent, pace.TimeFraction, reset, "", pace.Tone);
        }
        widget.SetData(state, Row(session), Row(week));
        panel.UpdateModel(Model());
    }

    private PanelModel Model() => new(windows, lastUpdated, lastError, signedOut);

    private void OnWidgetClicked()
    {
        if (signedOut && windows.Count == 0)
        {
            ShowLogin();
            return;
        }
        if (panel.Visible)
        {
            panel.HidePanel();
            return;
        }
        if (panel.JustHidden) return; // this click is what closed it
        panel.ShowAbove(widget.ScreenBounds, Model());
        if (lastUpdated is not DateTimeOffset updated || (DateTimeOffset.Now - updated).TotalSeconds > 20)
            _ = RefreshAsync();
    }

    private void ShowMenu(Point screenPoint)
    {
        menu.Show(screenPoint, ToolStripDropDownDirection.AboveRight);
        // Lets the menu close when you click elsewhere (the panel already does this when it's open).
        if (!panel.Visible) Native.SetForegroundWindow(menu.Handle);
    }

    private void BuildMenu()
    {
        ToolStripItem[] old = menu.Items.Cast<ToolStripItem>().ToArray();
        menu.Items.Clear();
        foreach (ToolStripItem item in old) item.Dispose();

        AddInfo(lastUpdated is DateTimeOffset updated ? $"Updated {Usage.ClockTime(updated)}"
            : signedOut ? "Not signed in" : "Not updated yet");
        menu.Items.Add(new ToolStripSeparator());
        AddAction("Refresh now", () => _ = RefreshAsync());
        AddAction("Open usage page in browser", () => OpenUrl(Config.UsagePageUrl));

        menu.Items.Add(new ToolStripSeparator());
        if (signedOut || windows.Count == 0) AddAction("Sign in to Claude…", ShowLogin);
        AddAction("Sign in with session key…", SignInWithSessionKey);
        if (!signedOut) AddAction("Sign out", () => _ = SignOutAsync());

        menu.Items.Add(new ToolStripSeparator());
        ToolStripMenuItem startup = AddAction("Start with Windows", ToggleStartup);
        startup.Checked = Startup.IsEnabled;
        if (widget.IsMoved) AddAction("Reset position (next to the clock)", widget.ResetPosition);
        AddInfo("Tip: drag it along the taskbar to move it");

        menu.Items.Add(new ToolStripSeparator());
        AddAction("Quit Usage Bar for Claude", Quit);
    }

    private void AddInfo(string text) => menu.Items.Add(new ToolStripMenuItem(text) { Enabled = false });

    private ToolStripMenuItem AddAction(string text, Action action)
    {
        var item = new ToolStripMenuItem(text, null, (_, _) => action());
        menu.Items.Add(item);
        return item;
    }

    // MARK: Signing in and out

    private void ShowLogin()
    {
        if (!ready) return;
        loginMode = true;
        browser.ShowForLogin();
        loginTimer.Start();
    }

    /// Watches the sign-in window and checks for a session once it has left the login page.
    private async Task PollLoginAsync()
    {
        if (!loginMode)
        {
            loginTimer.Stop();
            return;
        }
        if (loginProbeBusy) return;
        if (browser.Source is not Uri url || url.Host != "claude.ai") return;
        if (url.AbsolutePath == "/login" || url.AbsolutePath.StartsWith("/login/", StringComparison.Ordinal)) return;

        loginProbeBusy = true;
        try
        {
            ProbeResult result = await browser.ProbeAsync(settings.OrgId, 20000);
            if (loginMode) HandleProbe(result, fromLogin: true);
        }
        catch (Exception ex)
        {
            Log.Error(ex);
        }
        finally
        {
            loginProbeBusy = false;
        }
    }

    private void EndLoginMode()
    {
        loginMode = false;
        loginTimer.Stop();
    }

    private void FinishLogin()
    {
        EndLoginMode();
        browser.Hide();
        // Swap the full Claude web app for the lightweight anchor page on the next refresh.
        browser.NeedsReload = true;
    }

    private void SignInWithSessionKey()
    {
        if (!ready) return;
        panel.HidePanel();
        string key;
        using (var dialog = new SessionKeyDialog())
        {
            if (dialog.ShowDialog() != DialogResult.OK) return;
            key = dialog.SessionKey.Trim();
        }
        if (key.Length == 0) return;

        if (loginMode)
        {
            EndLoginMode();
            browser.Hide();
        }
        browser.SetSessionKey(key);
        browser.NeedsReload = true;
        signedOut = false;
        _ = RefreshAsync();
    }

    private async Task SignOutAsync()
    {
        panel.HidePanel();
        if (loginMode) EndLoginMode();
        browser.Hide();
        await browser.ClearAsync();
        windows = new List<UsageWindow>();
        lastUpdated = null;
        lastError = null;
        signedOut = true;
        didAutoPrompt = true;
        settings.OrgId = "";
        settings.HasSignedIn = false;
        settings.Save();
        browser.NeedsReload = true;
        Render();
    }

    // MARK: Other actions

    private void ToggleStartup()
    {
        try
        {
            Startup.Set(!Startup.IsEnabled);
        }
        catch (Exception ex)
        {
            MessageBox.Show($"Couldn't change Start with Windows.\n\n{ex.Message}", "Usage Bar for Claude",
                MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }
    }

    private static void OpenUrl(string url)
    {
        try
        {
            Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            Log.Error(ex);
        }
    }

    // MARK: System events (raised on another thread)

    private void OnUserPreferenceChanged(object? sender, UserPreferenceChangedEventArgs e) => ui.Post(_ => Render(), null);

    private void OnPowerModeChanged(object? sender, PowerModeChangedEventArgs e)
    {
        if (e.Mode != PowerModes.Resume) return;
        ui.Post(async _ =>
        {
            await Task.Delay(5000);
            await RefreshAsync();
        }, null);
    }

    // MARK: Quitting

    private void Quit()
    {
        quitting = true;
        refreshTimer.Stop();
        loginTimer.Stop();
        SystemEvents.UserPreferenceChanged -= OnUserPreferenceChanged;
        SystemEvents.PowerModeChanged -= OnPowerModeChanged;

        widget.Dispose();
        panel.Dispose();
        browser.AllowClose = true;
        browser.Close();
        browser.Dispose();
        ExitThread();
    }
}
