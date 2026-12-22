using System;
using System.Collections.Generic;
using System.Drawing;
using System.Globalization;
using System.Linq;
using System.Text.Json;

namespace UsageBarForClaude;

internal enum Band { Green, Yellow, Orange, Red }

internal sealed record UsageWindow(string Key, string Title, double Percent, DateTimeOffset? ResetsAt);

internal enum NoteTone { Muted, Warning, Critical }

/// <param name="TimeFraction">How much of the window has passed (0-1), or null when unknown.</param>
/// <param name="LimitAt">When the limit will be hit at the current pace, if before it resets.</param>
/// <param name="Note">Short note for the taskbar: "on pace", "limit ~8:50 PM", "limit reached".</param>
/// <param name="Sentence">Longer line for the panel, or null when there's nothing to warn about.</param>
internal sealed record PaceInfo(double? TimeFraction, DateTimeOffset? LimitAt, string Note, NoteTone Tone, string? Sentence);

internal static class Usage
{
    // MARK: Colours

    /// The whole percentage that is shown (half rounds up, like the Mac app).
    public static int Shown(double percent) => (int)Math.Round(percent, MidpointRounding.AwayFromZero);

    public static Band BandFor(double percent)
    {
        int shown = Shown(percent);
        if (shown > Config.OrangeUpTo) return Band.Red;
        if (shown > Config.YellowUpTo) return Band.Orange;
        if (shown > Config.GreenUpTo) return Band.Yellow;
        return Band.Green;
    }

    /// Bright colours: badges, progress bars, and text on a dark taskbar.
    public static Color Bright(Band band) => band switch
    {
        Band.Green => Color.FromArgb(52, 199, 89),
        Band.Yellow => Color.FromArgb(255, 204, 0),
        Band.Orange => Color.FromArgb(255, 149, 0),
        _ => Color.FromArgb(255, 59, 48),
    };

    /// Deeper colours: text on a light taskbar, where the bright ones are hard to read.
    public static Color Deep(Band band) => band switch
    {
        Band.Green => Color.FromArgb(27, 127, 59),
        Band.Yellow => Color.FromArgb(154, 103, 0),
        Band.Orange => Color.FromArgb(194, 65, 12),
        _ => Color.FromArgb(196, 43, 28),
    };

    // MARK: Formatting

    public static string Countdown(DateTimeOffset to, DateTimeOffset now)
    {
        long s = (long)(to - now).TotalSeconds;
        if (s <= 0) return "now";
        long d = s / 86400, h = s % 86400 / 3600, m = s % 3600 / 60;
        if (d > 0) return $"{d}d {h}h";
        if (h > 0) return $"{h}h {m}m";
        return $"{Math.Max(m, 1)}m";
    }

    /// "8:50 PM". The colon is fixed: some regional formats would otherwise give "8.50 PM".
    public static string ClockTime(DateTimeOffset at) =>
        at.ToLocalTime().ToString("h':'mm tt", CultureInfo.CurrentCulture);

    /// Reset time the way claude.ai writes it: "11:00 PM" today, otherwise "Sat 2:30 PM".
    public static string ResetShort(DateTimeOffset at, DateTimeOffset now) =>
        at.ToLocalTime().Date == now.ToLocalTime().Date ? ClockTime(at) : ResetLabel(at);

    /// "Resets at 11:00 PM" today, otherwise "Resets Sat 2:30 PM".
    public static string ResetSentence(DateTimeOffset at, DateTimeOffset now) =>
        at.ToLocalTime().Date == now.ToLocalTime().Date ? $"Resets at {ClockTime(at)}" : $"Resets {ResetLabel(at)}";

    public static string ResetLabel(DateTimeOffset at) =>
        at.ToLocalTime().ToString("ddd h':'mm tt", CultureInfo.CurrentCulture);

    public static string DisplayName(string key)
    {
        switch (key)
        {
            case "five_hour": return "Current session";
            case "seven_day": return "Weekly · all models";
            case "seven_day_opus": return "Weekly · Opus";
            case "seven_day_sonnet": return "Weekly · Sonnet";
            case "seven_day_omelette": return "Weekly · Claude Design";
            case "extra_usage": return "Extra usage";
        }
        string prefix = "", rest = key;
        if (key.StartsWith("seven_day_", StringComparison.Ordinal))
        {
            prefix = "Weekly · ";
            rest = key["seven_day_".Length..];
        }
        else if (key.StartsWith("five_hour_", StringComparison.Ordinal))
        {
            prefix = "Session · ";
            rest = key["five_hour_".Length..];
        }
        return prefix + CultureInfo.InvariantCulture.TextInfo.ToTitleCase(rest.Replace('_', ' '));
    }

    // MARK: Pace and forecast

    /// Length of a limit's window, when it is a rolling session or a weekly limit.
    public static TimeSpan? WindowLength(string key) =>
        key == "five_hour" || key.StartsWith("five_hour_", StringComparison.Ordinal) ? TimeSpan.FromHours(5)
        : key == "seven_day" || key.StartsWith("seven_day_", StringComparison.Ordinal) ? TimeSpan.FromDays(7)
        : null;

    /// Compares how much of a limit is used with how much of its window has passed.
    /// Using it faster than time passes means you'll hit the limit before it resets;
    /// a straight-line projection says roughly when.
    public static PaceInfo Pace(UsageWindow? window, DateTimeOffset now)
    {
        if (window == null) return new PaceInfo(null, null, "", NoteTone.Muted, null);
        TimeSpan? length = WindowLength(window.Key);
        if (length == null || window.ResetsAt is not DateTimeOffset reset)
            return new PaceInfo(null, null, window.Percent > 0 ? "" : "not started", NoteTone.Muted, null);

        double total = length.Value.TotalSeconds;
        double elapsed = Math.Clamp(total - (reset - now).TotalSeconds, 0, total);
        double timeFraction = elapsed / total;
        double used = window.Percent;

        if (used >= 100)
            return new PaceInfo(timeFraction, now, "limit reached", NoteTone.Critical,
                $"You've reached this limit. It resets {ResetLabel(reset)}.");

        // Too early in the window for a projection to mean much.
        double minimumElapsed = length.Value.TotalHours <= 5 ? 300 : 7200;
        bool ahead = used > timeFraction * 100 + 1;
        if (!ahead || used <= 0 || elapsed < minimumElapsed)
            return new PaceInfo(timeFraction, null, "on pace", NoteTone.Muted, null);

        double secondsToLimit = (100 - used) / (used / elapsed);
        DateTimeOffset limitAt = now.AddSeconds(secondsToLimit);
        if (limitAt >= reset) return new PaceInfo(timeFraction, null, "on pace", NoteTone.Muted, null);

        NoteTone tone = secondsToLimit <= 30 * 60 || used > Config.OrangeUpTo ? NoteTone.Critical : NoteTone.Warning;
        string when = FormatAround(limitAt, now);
        return new PaceInfo(timeFraction, limitAt, $"limit ~{when}", tone,
            $"At this pace you'd hit the limit around {when} (an estimate).");
    }

    /// "8:50 PM" today, otherwise "Thu 4 PM"; rounded to 5 minutes, since it's an estimate.
    public static string FormatAround(DateTimeOffset at, DateTimeOffset now)
    {
        DateTimeOffset local = at.ToLocalTime();
        local = local.AddSeconds(-local.Second).AddMilliseconds(-local.Millisecond);
        int minute = (int)Math.Round(local.Minute / 5.0, MidpointRounding.AwayFromZero) * 5;
        local = local.AddMinutes(minute - local.Minute);
        if (local.Date == now.ToLocalTime().Date) return local.ToString("h':'mm tt", CultureInfo.CurrentCulture);
        return local.Minute == 0
            ? local.ToString("ddd h tt", CultureInfo.CurrentCulture)
            : local.ToString("ddd h':'mm tt", CultureInfo.CurrentCulture);
    }

    // MARK: Parsing

    private static readonly string[] Headline = { "five_hour", "seven_day" };
    private static readonly string[] Known = { "five_hour", "seven_day", "seven_day_opus", "seven_day_sonnet", "seven_day_omelette" };

    /// Turns the usage response into rows. The two headline windows come first;
    /// anything else that carries a percentage is listed after them, so new
    /// limits show up without a code change.
    public static List<UsageWindow> Parse(JsonElement usage)
    {
        var result = new List<UsageWindow>();
        if (usage.ValueKind != JsonValueKind.Object) return result;

        var others = usage.EnumerateObject()
            .Select(p => p.Name)
            .Where(k => !Known.Contains(k))
            .OrderBy(k => k, StringComparer.Ordinal);

        foreach (string key in Known.Concat(others))
        {
            if (!usage.TryGetProperty(key, out JsonElement raw)) continue;
            if (raw.ValueKind == JsonValueKind.Object)
            {
                if (raw.TryGetProperty("is_enabled", out JsonElement enabled) && enabled.ValueKind == JsonValueKind.False) continue;
                double? percent = Number(raw, "utilization") ?? Number(raw, "used_percentage");
                if (percent == null && Headline.Contains(key)) percent = 0;
                if (percent == null) continue;
                result.Add(new UsageWindow(key, DisplayName(key), percent.Value, Date(raw, "resets_at")));
            }
            else if (raw.ValueKind == JsonValueKind.Null && Headline.Contains(key))
            {
                // Present but empty: nothing used in this window yet.
                result.Add(new UsageWindow(key, DisplayName(key), 0, null));
            }
        }
        return result;
    }

    private static double? Number(JsonElement obj, string name)
    {
        if (!obj.TryGetProperty(name, out JsonElement v)) return null;
        if (v.ValueKind == JsonValueKind.Number && v.TryGetDouble(out double d)) return d;
        if (v.ValueKind == JsonValueKind.String &&
            double.TryParse(v.GetString(), NumberStyles.Float, CultureInfo.InvariantCulture, out double s)) return s;
        return null;
    }

    private static DateTimeOffset? Date(JsonElement obj, string name)
    {
        if (!obj.TryGetProperty(name, out JsonElement v)) return null;
        if (v.ValueKind == JsonValueKind.String &&
            DateTimeOffset.TryParse(v.GetString(), CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out DateTimeOffset date))
            return date;
        if (v.ValueKind == JsonValueKind.Number && v.TryGetDouble(out double n))
            return n > 1e12 ? DateTimeOffset.FromUnixTimeMilliseconds((long)n) : DateTimeOffset.FromUnixTimeSeconds((long)n);
        return null;
    }

    // MARK: Usage request (runs inside the web view, same as the Mac app)

    /// Wraps the request so its answer comes back through window.chrome.webview.postMessage;
    /// WebView2's ExecuteScriptAsync does not wait for promises.
    public const string ProbeWrapper = """
(async (cachedOrg) => {
__PROBE_BODY__
})(__CACHED_ORG__).then(
  r => window.chrome.webview.postMessage(JSON.stringify({ probeId: __PROBE_ID__, result: String(r) })),
  e => window.chrome.webview.postMessage(JSON.stringify({ probeId: __PROBE_ID__, result: JSON.stringify({ state: 'error', message: String(e) }) }))
);
""";

    // PROBE-BEGIN (identical to the Mac app's request)
    public const string ProbeBody = """
const ctl = new AbortController();
const timer = setTimeout(() => ctl.abort(), 20000);
try {
  const opts = { credentials: 'include', headers: { accept: 'application/json' }, signal: ctl.signal };
  const usageURL = id => 'https://claude.ai/api/organizations/' + id + '/usage';
  if (cachedOrg) {
    const u = await fetch(usageURL(cachedOrg), opts);
    if (u.ok) return JSON.stringify({ state: 'ok', orgId: cachedOrg, usage: await u.json() });
  }
  const r = await fetch('https://claude.ai/api/organizations', opts);
  if (r.status === 401 || r.status === 403) return JSON.stringify({ state: 'signedOut' });
  if (!r.ok) return JSON.stringify({ state: 'error', message: 'claude.ai returned HTTP ' + r.status });
  const orgs = await r.json();
  if (!Array.isArray(orgs) || orgs.length === 0) {
    return JSON.stringify({ state: 'error', message: 'No organization found on this account' });
  }
  const m = document.cookie.match(/(?:^|;\s*)lastActiveOrg=([^;]+)/);
  const last = m ? decodeURIComponent(m[1]) : null;
  const rank = o => (o.uuid === last ? 0 : (Array.isArray(o.capabilities) && o.capabilities.includes('chat')) ? 1 : 2);
  orgs.sort((a, b) => rank(a) - rank(b));
  let lastStatus = 0;
  for (const o of orgs) {
    const u = await fetch(usageURL(o.uuid), opts);
    if (u.ok) return JSON.stringify({ state: 'ok', orgId: o.uuid, usage: await u.json() });
    lastStatus = u.status;
  }
  return JSON.stringify({ state: 'error', message: 'Usage request returned HTTP ' + lastStatus });
} catch (e) {
  return JSON.stringify({ state: 'error', message: String(e && e.message ? e.message : e) });
} finally {
  clearTimeout(timer);
}
""";
    // PROBE-END
}
