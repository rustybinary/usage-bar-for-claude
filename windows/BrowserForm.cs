using System;
using System.Collections.Generic;
using System.Drawing;
using System.Globalization;
using System.Text.Json;
using System.Threading.Tasks;
using System.Windows.Forms;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.WinForms;

namespace UsageBarForClaude;

internal sealed record ProbeResult(string? Json, string? Failure);

/// <summary>
/// Hosts the web view that is signed in to claude.ai. It stays hidden, except as the
/// "Sign in to Claude" window. Usage requests run inside it, from the claude.ai origin.
/// </summary>
internal sealed class BrowserForm : Form
{
    private readonly WebView2 web = new() { Dock = DockStyle.Fill };
    private readonly Dictionary<int, TaskCompletionSource<string>> pendingProbes = new();
    private TaskCompletionSource<bool>? pendingNavigation;
    private int nextProbeId = 1;

    /// Set when the page should be loaded afresh before the next request.
    public bool NeedsReload { get; set; }

    /// Closing the window from its title bar only hides it, unless this is set.
    public bool AllowClose { get; set; }

    /// Raised when the person closes the sign-in window.
    public event EventHandler? LoginWindowClosed;

    public BrowserForm()
    {
        Text = "Sign in to Claude";
        Icon = AppIcon.Get();
        StartPosition = FormStartPosition.CenterScreen;
        AutoScaleDimensions = new SizeF(96f, 96f);
        AutoScaleMode = AutoScaleMode.Dpi;
        ClientSize = new Size(480, 720);
        MinimumSize = new Size(360, 480);
        Controls.Add(web);
    }

    public Uri? Source => web.CoreWebView2 == null ? null : web.Source;

    public bool IsOnClaude => Source is Uri url && url.Host == "claude.ai";

    public async Task InitAsync()
    {
        // Create the window handles now so the web view can start without being shown.
        _ = Handle;
        _ = web.Handle;

        var environment = await CoreWebView2Environment.CreateAsync(null, AppSettings.WebViewDataDir);
        await web.EnsureCoreWebView2Async(environment);

        CoreWebView2 core = web.CoreWebView2;
        core.Settings.AreDevToolsEnabled = false;
        core.Settings.IsStatusBarEnabled = false;
        core.WebMessageReceived += OnWebMessage;
        core.NavigationCompleted += OnNavigationCompleted;
        core.ProcessFailed += (_, _) => NeedsReload = true;
    }

    public void Navigate(Uri url) => web.CoreWebView2?.Navigate(url.AbsoluteUri);

    /// Loads a page and waits for it; false only when claude.ai could not be reached at all.
    public async Task<bool> NavigateAndWaitAsync(Uri url, int timeoutMs = 30000)
    {
        pendingNavigation?.TrySetResult(false);
        var tcs = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        pendingNavigation = tcs;
        Navigate(url);
        Task finished = await Task.WhenAny(tcs.Task, Task.Delay(timeoutMs));
        if (finished != tcs.Task)
        {
            tcs.TrySetResult(false);
            return false;
        }
        return await tcs.Task;
    }

    private void OnNavigationCompleted(object? sender, CoreWebView2NavigationCompletedEventArgs e)
    {
        TaskCompletionSource<bool>? tcs = pendingNavigation;
        pendingNavigation = null;
        // Any HTTP answer counts as reached; the request itself reports sign-in problems.
        tcs?.TrySetResult(e.IsSuccess || e.HttpStatusCode > 0);
    }

    /// Asks claude.ai for the usage figures; returns the JSON text the script produced.
    public async Task<ProbeResult> ProbeAsync(string cachedOrg, int timeoutMs = 30000)
    {
        CoreWebView2? core = web.CoreWebView2;
        if (core == null) return new ProbeResult(null, "The browser component is not ready");

        int id = nextProbeId++;
        var tcs = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        pendingProbes[id] = tcs;

        string script = Usage.ProbeWrapper
            .Replace("__PROBE_ID__", id.ToString(CultureInfo.InvariantCulture))
            .Replace("__CACHED_ORG__", JsonSerializer.Serialize(cachedOrg))
            .Replace("__PROBE_BODY__", Usage.ProbeBody);

        try
        {
            await core.ExecuteScriptAsync(script);
        }
        catch (Exception ex)
        {
            pendingProbes.Remove(id);
            NeedsReload = true;
            return new ProbeResult(null, ex.Message);
        }

        Task finished = await Task.WhenAny(tcs.Task, Task.Delay(timeoutMs));
        pendingProbes.Remove(id);
        if (finished != tcs.Task)
        {
            NeedsReload = true;
            return new ProbeResult(null, "claude.ai did not answer in time");
        }
        return new ProbeResult(await tcs.Task, null);
    }

    private void OnWebMessage(object? sender, CoreWebView2WebMessageReceivedEventArgs e)
    {
        if (!Uri.TryCreate(e.Source, UriKind.Absolute, out Uri? source) || source.Host != "claude.ai") return;

        string? message;
        try
        {
            message = e.TryGetWebMessageAsString();
        }
        catch (ArgumentException)
        {
            return;
        }
        if (string.IsNullOrEmpty(message)) return;

        try
        {
            using JsonDocument doc = JsonDocument.Parse(message);
            JsonElement root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object) return;
            if (!root.TryGetProperty("probeId", out JsonElement idElement) || !idElement.TryGetInt32(out int id)) return;
            if (!pendingProbes.TryGetValue(id, out TaskCompletionSource<string>? tcs)) return;
            string result = root.TryGetProperty("result", out JsonElement r) && r.ValueKind == JsonValueKind.String
                ? r.GetString() ?? ""
                : "";
            tcs.TrySetResult(result);
        }
        catch (JsonException)
        {
            // Not one of ours.
        }
    }

    // MARK: Signing in and out

    public void ShowForLogin()
    {
        Navigate(Config.LoginUrl);
        Show();
        if (WindowState == FormWindowState.Minimized) WindowState = FormWindowState.Normal;
        Activate();
    }

    public void SetSessionKey(string value)
    {
        CoreWebView2? core = web.CoreWebView2;
        if (core == null) return;
        CoreWebView2Cookie cookie = core.CookieManager.CreateCookie("sessionKey", value, ".claude.ai", "/");
        cookie.IsSecure = true;
        cookie.IsHttpOnly = true;
        cookie.Expires = DateTime.Now.AddDays(180);
        core.CookieManager.AddOrUpdateCookie(cookie);
    }

    /// Deletes the app's cookies and other web data.
    public async Task ClearAsync()
    {
        CoreWebView2? core = web.CoreWebView2;
        if (core == null) return;
        core.CookieManager.DeleteAllCookies();
        try
        {
            await core.Profile.ClearBrowsingDataAsync();
        }
        catch (Exception ex)
        {
            Log.Error(ex);
        }
    }

    protected override void OnFormClosing(FormClosingEventArgs e)
    {
        if (!AllowClose && e.CloseReason == CloseReason.UserClosing)
        {
            e.Cancel = true;
            Hide();
            LoginWindowClosed?.Invoke(this, EventArgs.Empty);
            return;
        }
        base.OnFormClosing(e);
    }
}
