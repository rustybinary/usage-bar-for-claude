using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Linq;
using System.Windows.Forms;

namespace UsageBarForClaude;

internal sealed record PanelModel(IReadOnlyList<UsageWindow> Windows, DateTimeOffset? Updated, string? Error, bool SignedOut);

/// <summary>
/// The panel that opens above the taskbar widget when you click it, styled like
/// Windows 11's own flyouts: every limit with a bar and its reset time, then
/// Refresh, Usage page and Settings. It closes when you click anywhere else.
/// </summary>
internal sealed class UsagePanel : Form
{
    private const float PanelWidth = 340;

    public event EventHandler? RefreshRequested;
    public event EventHandler? SignInRequested;
    public event EventHandler? UsagePageRequested;
    public event EventHandler<Point>? SettingsRequested;

    private readonly List<(RectangleF Rect, string Id)> buttons = new();
    private PanelModel model = new(Array.Empty<UsageWindow>(), null, null, false);
    private Rectangle anchor;
    private string? hot;
    private bool light = true;
    private DateTime hiddenAtUtc = DateTime.MinValue;

    public UsagePanel()
    {
        Text = "Claude usage";
        FormBorderStyle = FormBorderStyle.None;
        ShowInTaskbar = false;
        StartPosition = FormStartPosition.Manual;
        TopMost = true;
        KeyPreview = true;
        AutoScaleMode = AutoScaleMode.None;
        SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer |
                 ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);
    }

    protected override CreateParams CreateParams
    {
        get
        {
            CreateParams cp = base.CreateParams;
            cp.ClassStyle |= 0x00020000; // CS_DROPSHADOW
            cp.ExStyle |= Native.WS_EX_TOOLWINDOW;
            return cp;
        }
    }

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        int round = Native.DWMWCP_ROUND; // rounded corners on Windows 11; ignored on Windows 10
        Native.DwmSetWindowAttribute(Handle, Native.DWMWA_WINDOW_CORNER_PREFERENCE, ref round, sizeof(int));
    }

    /// True right after the panel closed itself, so the click that closed it doesn't reopen it.
    public bool JustHidden => (DateTime.UtcNow - hiddenAtUtc).TotalMilliseconds < 400;

    private float K => DeviceDpi / 96f;

    public void ShowAbove(Rectangle anchorBounds, PanelModel newModel)
    {
        anchor = anchorBounds;
        model = newModel;
        hot = null;
        ApplyLayout();
        Show();
        Activate();
        Native.SetForegroundWindow(Handle);
    }

    public void UpdateModel(PanelModel newModel)
    {
        model = newModel;
        if (!Visible) return;
        ApplyLayout();
        Invalidate();
    }

    public void HidePanel()
    {
        if (!Visible) return;
        hiddenAtUtc = DateTime.UtcNow;
        Hide();
    }

    protected override void OnDeactivate(EventArgs e)
    {
        base.OnDeactivate(e);
        HidePanel();
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        if (e.KeyCode == Keys.Escape) HidePanel();
        base.OnKeyDown(e);
    }

    private void ApplyLayout()
    {
        light = Theme.AppsAreLight();
        float k = K;
        int width = (int)Math.Round(PanelWidth * k);
        int height = (int)Math.Ceiling(LayoutContent(null, width, k));

        Rectangle around = anchor.IsEmpty ? new Rectangle(Cursor.Position, new Size(1, 1)) : anchor;
        Rectangle work = Screen.FromRectangle(around).WorkingArea;
        int margin = (int)(10 * k);
        int x = Math.Clamp(around.Left + around.Width / 2 - width / 2, work.Left + margin, Math.Max(work.Left + margin, work.Right - width - margin));
        int y = around.Top >= work.Bottom - margin
            ? work.Bottom - height - margin          // widget is in the taskbar: sit just above it
            : around.Top - height - (int)(8 * k);    // floating widget: sit above it
        if (y < work.Top) y = Math.Min(around.Bottom + (int)(8 * k), work.Bottom - height);
        Bounds = new Rectangle(x, y, width, height);
    }

    // MARK: Drawing (the same code measures and paints, so they always agree)

    private readonly record struct Palette(Color Back, Color Text, Color Secondary, Color Track,
        Color Divider, Color Hover, Color Warning, Color Border);

    private static Palette Colors(bool lightTheme) => lightTheme
        ? new Palette(Color.FromArgb(249, 249, 249), Color.FromArgb(26, 26, 26), Color.FromArgb(96, 96, 96),
            Color.FromArgb(30, 0, 0, 0), Color.FromArgb(24, 0, 0, 0), Color.FromArgb(16, 0, 0, 0),
            Color.FromArgb(194, 65, 12), Color.FromArgb(46, 0, 0, 0))
        : new Palette(Color.FromArgb(40, 40, 40), Color.FromArgb(255, 255, 255), Color.FromArgb(200, 200, 200),
            Color.FromArgb(52, 255, 255, 255), Color.FromArgb(30, 255, 255, 255), Color.FromArgb(24, 255, 255, 255),
            Color.FromArgb(255, 159, 67), Color.FromArgb(44, 255, 255, 255));

    protected override void OnPaint(PaintEventArgs e)
    {
        Palette c = Colors(light);
        Graphics g = e.Graphics;
        g.Clear(c.Back);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        LayoutContent(g, ClientSize.Width, K);
        using var border = new Pen(c.Border, 1f);
        g.DrawRectangle(border, 0, 0, ClientSize.Width - 1, ClientSize.Height - 1);
    }

    /// Lays out (and, with a Graphics, paints) the panel. Returns the height it needs.
    private float LayoutContent(Graphics? g, int width, float k)
    {
        Palette c = Colors(light);
        buttons.Clear();
        float pad = 18 * k;
        float inner = width - 2 * pad;
        float y = 16 * k;

        using var title = new Font(Theme.FontFamilyName, 14.5f * k, FontStyle.Bold, GraphicsUnit.Pixel);
        using var body = new Font(Theme.FontFamilyName, 12.5f * k, FontStyle.Regular, GraphicsUnit.Pixel);
        using var strong = new Font(Theme.FontFamilyName, 13.5f * k, FontStyle.Bold, GraphicsUnit.Pixel);
        using var small = new Font(Theme.FontFamilyName, 11.5f * k, FontStyle.Regular, GraphicsUnit.Pixel);

        DrawText(g, "Claude usage", title, c.Text, pad, y, inner, 22 * k);
        if (model.Updated is DateTimeOffset updated)
            DrawText(g, $"Updated {Usage.ClockTime(updated)}", small, c.Secondary, pad, y, inner, 22 * k, alignRight: true);
        y += 36 * k;

        if (model.Windows.Count > 0)
        {
            DateTimeOffset now = DateTimeOffset.Now;
            foreach (UsageWindow w in model.Windows)
            {
                Band band = Usage.BandFor(w.Percent);
                PaceInfo pace = Usage.Pace(w, now);
                DrawText(g, w.Title, body, c.Text, pad, y, inner - 64 * k, 20 * k);
                DrawText(g, $"{Math.Clamp(Usage.Shown(w.Percent), 0, 100)}%", strong, Theme.BandColor(band, light), pad, y, inner, 20 * k, alignRight: true);
                y += 25 * k;
                DrawBar(g, new RectangleF(pad, y, inner, 6 * k), w.Percent, band, c.Track, pace.TimeFraction, c.Text, k);
                y += 12 * k;
                string detail = w.ResetsAt is DateTimeOffset r
                    ? (r > now ? $"{Usage.ResetSentence(r, now)} · in {Usage.Countdown(r, now)}" : "Resetting…")
                    : (w.Key == "extra_usage" ? "Monthly extra usage" : "Not started yet");
                DrawText(g, detail, small, c.Secondary, pad, y, inner, 17 * k);
                if (pace.Sentence != null)
                {
                    y += 18 * k;
                    Color tone = pace.Tone == NoteTone.Critical ? Theme.BandColor(Band.Red, light) : Theme.BandColor(Band.Orange, light);
                    using var bold = new Font(small, FontStyle.Bold);
                    DrawText(g, pace.Sentence, bold, tone, pad, y, inner, 17 * k);
                }
                y += 30 * k;
            }
            if (model.Error != null)
            {
                DrawText(g, $"Last refresh failed: {model.Error}", small, c.Warning, pad, y - 6 * k, inner, 17 * k);
                y += 20 * k;
            }
        }
        else
        {
            string message = model.SignedOut ? "Sign in to Claude to see your session and weekly usage here."
                : model.Error != null ? $"Couldn't load your usage: {model.Error}"
                : "Loading your usage…";
            DrawText(g, message, body, model.Error != null && !model.SignedOut ? c.Warning : c.Secondary, pad, y, inner, 40 * k, wrap: true);
            y += 50 * k;
        }

        if (g != null)
        {
            using var divider = new Pen(c.Divider, Math.Max(1f, k));
            g.DrawLine(divider, pad, y, width - pad, y);
        }
        y += 10 * k;

        float buttonHeight = 32 * k;
        float x = pad - 10 * k;
        bool needsSignIn = model.SignedOut;
        x = DrawButton(g, needsSignIn ? "signin" : "refresh", needsSignIn ? "Sign in" : "Refresh", x, y, buttonHeight, body, c, primary: true, k);
        DrawButton(g, "usage", "Usage page", x, y, buttonHeight, body, c, primary: false, k);
        float settingsWidth = ButtonWidth("Settings", body, k);
        DrawButton(g, "settings", "Settings", width - pad + 10 * k - settingsWidth, y, buttonHeight, body, c, primary: false, k);
        y += buttonHeight + 12 * k;
        return y;
    }

    private static void DrawText(Graphics? g, string text, Font font, Color color, float x, float y, float w, float h,
        bool alignRight = false, bool wrap = false)
    {
        if (g == null || text.Length == 0) return;
        TextFormatFlags flags = TextFormatFlags.NoPadding | (alignRight ? TextFormatFlags.Right : TextFormatFlags.Left);
        flags |= wrap ? TextFormatFlags.WordBreak | TextFormatFlags.Top : TextFormatFlags.SingleLine | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis;
        TextRenderer.DrawText(g, text, font, Rectangle.Round(new RectangleF(x, y, w, h)), color, flags);
    }

    /// Bar = how much is used; the thin tick = how much of the window has passed.
    private static void DrawBar(Graphics? g, RectangleF bar, double percent, Band band, Color track,
        double? timeFraction, Color tickColor, float k)
    {
        if (g == null) return;
        using (GraphicsPath trackPath = Shapes.Rounded(bar, bar.Height / 2f))
        using (var trackBrush = new SolidBrush(track))
        {
            g.FillPath(trackBrush, trackPath);
        }
        float fraction = (float)Math.Clamp(percent / 100, 0, 1);
        if (fraction > 0)
        {
            var filled = new RectangleF(bar.X, bar.Y, Math.Max(bar.Width * fraction, bar.Height), bar.Height);
            using GraphicsPath fillPath = Shapes.Rounded(filled, bar.Height / 2f);
            using var fillBrush = new SolidBrush(Usage.Bright(band));
            g.FillPath(fillBrush, fillPath);
        }
        if (timeFraction is double t)
        {
            float x = bar.X + bar.Width * (float)Math.Clamp(t, 0, 1);
            var tick = new RectangleF(x - k, bar.Y - 3 * k, 2 * k, bar.Height + 6 * k);
            using GraphicsPath tickPath = Shapes.Rounded(tick, k);
            using var tickBrush = new SolidBrush(tickColor);
            g.FillPath(tickBrush, tickPath);
        }
    }

    private static float ButtonWidth(string text, Font font, float k) =>
        TextRenderer.MeasureText(text, font, Size.Empty, TextFormatFlags.NoPadding).Width + 22 * k;

    private float DrawButton(Graphics? g, string id, string text, float x, float y, float h, Font font, Palette c, bool primary, float k)
    {
        float w = ButtonWidth(text, font, k);
        var rect = new RectangleF(x, y, w, h);
        buttons.Add((rect, id));
        if (g != null)
        {
            if (hot == id)
            {
                using GraphicsPath path = Shapes.Rounded(rect, 6 * k);
                using var brush = new SolidBrush(c.Hover);
                g.FillPath(brush, path);
            }
            using Font face = primary ? new Font(font, FontStyle.Bold) : (Font)font.Clone();
            TextRenderer.DrawText(g, text, face, Rectangle.Round(rect), c.Text,
                TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.NoPadding);
        }
        return x + w + 4 * k;
    }

    // MARK: Mouse

    private string? HitTest(Point p) => buttons.FirstOrDefault(b => b.Rect.Contains(p)).Id;

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        string? id = HitTest(e.Location);
        if (id == hot) return;
        hot = id;
        Cursor = id != null ? Cursors.Hand : Cursors.Default;
        Invalidate();
    }

    protected override void OnMouseLeave(EventArgs e)
    {
        base.OnMouseLeave(e);
        if (hot == null) return;
        hot = null;
        Invalidate();
    }

    protected override void OnMouseUp(MouseEventArgs e)
    {
        base.OnMouseUp(e);
        if (e.Button != MouseButtons.Left) return;
        (RectangleF rect, string? id) = buttons.FirstOrDefault(b => b.Rect.Contains(e.Location));
        switch (id)
        {
            case "refresh":
                RefreshRequested?.Invoke(this, EventArgs.Empty);
                break;
            case "signin":
                SignInRequested?.Invoke(this, EventArgs.Empty);
                break;
            case "usage":
                HidePanel();
                UsagePageRequested?.Invoke(this, EventArgs.Empty);
                break;
            case "settings":
                SettingsRequested?.Invoke(this, PointToScreen(new Point((int)rect.Left, (int)rect.Top)));
                break;
        }
    }
}
