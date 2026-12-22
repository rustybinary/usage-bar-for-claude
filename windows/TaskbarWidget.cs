using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Drawing.Text;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace UsageBarForClaude;

internal enum WidgetState { Loading, SignedOut, Error, Ok }

/// <summary>One line of the widget: "5h  62%  [bar with a time tick]  resets 11:00 PM" (Note is optional).</summary>
internal sealed record WidgetRow(double Percent, double? TimeFraction, string Reset, string Note, NoteTone Tone);

/// <summary>
/// The usage display that sits inside the Windows taskbar, just left of the
/// notification area. Two rows, session (5h) and week (7d), each with its %,
/// a bar, a white tick showing how much of that window has passed (bar past the tick =
/// using it faster than time passes), and when it resets.
///
/// It is a see-through child window of the taskbar, so it moves, hides and
/// auto-hides with the taskbar. If the taskbar can't host it (vertical taskbar,
/// unusual shell), it floats just above the taskbar instead.
/// Drag it to move it along the taskbar; the spot is remembered.
/// </summary>
internal sealed class TaskbarWidget : NativeWindow, IDisposable
{
    // Sizes at 100% display scaling; everything is multiplied by the DPI scale.
    private const float Pad = 10, LabelGap = 6, ValueGap = 7, BarWidth = 56, BarHeight = 5, NoteGap = 9, ResetGap = 10;
    private const float TickWidth = 2, TickHeight = 12, RowHeight = 18;
    private const float LabelPx = 11.5f, ValuePx = 12.5f;

    private readonly AppSettings settings;
    private readonly System.Windows.Forms.Timer watchTimer = new() { Interval = 1000 };

    private IntPtr taskbar;
    private bool embedded;
    private bool embedFailed;
    private float scale = 1f;
    private string lastSignature = "";

    private bool hover, pressed, dragging, trackingLeave;
    private Point pressCursor;
    private Rectangle pressBounds;

    private WidgetState state = WidgetState.Loading;
    private WidgetRow? session, week;

    public event EventHandler? Clicked;
    public event EventHandler? RightClicked;

    public TaskbarWidget(AppSettings settings)
    {
        this.settings = settings;
        watchTimer.Tick += (_, _) => Watch();
    }

    /// True once the person has dragged it somewhere other than the default spot.
    public bool IsMoved => settings.WidgetOffset != null || settings.FloatX != null;

    /// Where the widget is on screen, for placing the usage panel above it.
    public Rectangle ScreenBounds =>
        Handle != IntPtr.Zero && Native.GetWindowRect(Handle, out Native.RECT r) ? r.ToRectangle() : Rectangle.Empty;

    public void Start()
    {
        Attach();
        watchTimer.Start();
    }

    public void SetData(WidgetState newState, WidgetRow? sessionRow, WidgetRow? weekRow)
    {
        state = newState;
        session = sessionRow;
        week = weekRow;
        Render(force: false);
    }

    public void ResetPosition()
    {
        settings.WidgetOffset = null;
        settings.FloatX = null;
        settings.FloatY = null;
        settings.Save();
        Render(force: true);
    }

    public void Dispose()
    {
        watchTimer.Stop();
        watchTimer.Dispose();
        if (Handle != IntPtr.Zero) DestroyHandle();
    }

    // MARK: Living in the taskbar

    private static bool IsHorizontalTaskbar(IntPtr hWnd) =>
        hWnd != IntPtr.Zero && Native.GetWindowRect(hWnd, out Native.RECT r) && r.Right - r.Left > r.Bottom - r.Top;

    private void Attach()
    {
        if (Handle != IntPtr.Zero) DestroyHandle();
        embedded = false;
        taskbar = Native.FindWindow("Shell_TrayWnd", null);

        if (!embedFailed && IsHorizontalTaskbar(taskbar))
        {
            try
            {
                CreateHandle(new CreateParams
                {
                    Caption = "Usage Bar for Claude",
                    Parent = taskbar,
                    Style = Native.WS_CHILD | Native.WS_VISIBLE | Native.WS_CLIPSIBLINGS,
                    ExStyle = Native.WS_EX_LAYERED | Native.WS_EX_TOOLWINDOW | Native.WS_EX_NOACTIVATE,
                    Width = 1,
                    Height = 1,
                });
                embedded = true;
            }
            catch (Exception ex)
            {
                embedFailed = true;
                Log.Error(ex);
            }
        }

        if (!embedded)
        {
            if (Handle != IntPtr.Zero) DestroyHandle();
            CreateHandle(new CreateParams
            {
                Caption = "Usage Bar for Claude",
                Style = Native.WS_POPUP | Native.WS_VISIBLE,
                ExStyle = Native.WS_EX_LAYERED | Native.WS_EX_TOOLWINDOW | Native.WS_EX_TOPMOST | Native.WS_EX_NOACTIVATE,
                Width = 1,
                Height = 1,
            });
        }

        lastSignature = "";
        Render(force: true);
    }

    /// Runs every second: follows the taskbar when Explorer restarts, the taskbar
    /// moves or resizes, the scaling or theme changes, and stays above the
    /// taskbar's own content.
    private void Watch()
    {
        IntPtr current = Native.FindWindow("Shell_TrayWnd", null);
        bool reattach = Handle == IntPtr.Zero
            || (embedded && (current != taskbar || !Native.IsWindow(taskbar) || !IsHorizontalTaskbar(taskbar)))
            || (!embedded && !embedFailed && IsHorizontalTaskbar(current));
        if (reattach)
        {
            Attach();
            return;
        }
        if (embedded && Native.GetWindow(taskbar, Native.GW_CHILD) != Handle)
            Native.SetWindowPos(Handle, Native.HWND_TOP, 0, 0, 0, 0, Native.SWP_NOMOVE | Native.SWP_NOSIZE | Native.SWP_NOACTIVATE);
        Render(force: false);
    }

    /// Default spot: just left of the notification area (the ^ arrow, icons and clock).
    private int DefaultRight(Rectangle tb, float k)
    {
        IntPtr tray = Native.FindWindowEx(taskbar, IntPtr.Zero, "TrayNotifyWnd", null);
        if (tray != IntPtr.Zero && Native.GetWindowRect(tray, out Native.RECT tr))
        {
            Rectangle t = tr.ToRectangle();
            if (t.Width > 40 * k && t.Left > tb.Left + tb.Width / 2) return t.Left - (int)(4 * k);
        }
        return tb.Right - (int)(330 * k); // roughly the width of the Windows 11 notification area
    }

    // MARK: Drawing

    private readonly record struct Layout(Rectangle Bounds, float Scale, bool Light);

    private Layout ComputeLayout()
    {
        uint dpi = Native.GetDpiForWindow(embedded ? taskbar : Handle);
        float k = dpi == 0 ? 1f : dpi / 96f;
        bool light = embedded ? Theme.TaskbarIsLight() : Theme.AppsAreLight();
        int width = (int)Math.Ceiling(ContentWidth(k));

        if (embedded && Native.GetWindowRect(taskbar, out Native.RECT tr))
        {
            Rectangle tb = tr.ToRectangle();
            int right = settings.WidgetOffset is int offset ? tb.Right - (int)Math.Round(offset * k) : DefaultRight(tb, k);
            int minLeft = tb.Left + (int)(4 * k);
            int maxLeft = Math.Max(minLeft, tb.Right - width - (int)(4 * k));
            int left = Math.Clamp(right - width, minLeft, maxLeft);
            var origin = new Native.POINT(left, tb.Top);
            Native.ScreenToClient(taskbar, ref origin);
            return new Layout(new Rectangle(origin.X, origin.Y, width, tb.Height), k, light);
        }

        int height = (int)Math.Ceiling(40 * k);
        Rectangle work = settings.FloatX is int fx && settings.FloatY is int fy
            ? Screen.FromPoint(new Point(fx, fy)).WorkingArea
            : Screen.PrimaryScreen?.WorkingArea ?? new Rectangle(0, 0, 1280, 720);
        int x = settings.FloatX ?? work.Right - width - (int)(16 * k);
        int y = settings.FloatY ?? work.Bottom - height - (int)(16 * k);
        x = Math.Clamp(x, work.Left, Math.Max(work.Left, work.Right - width));
        y = Math.Clamp(y, work.Top, Math.Max(work.Top, work.Bottom - height));
        return new Layout(new Rectangle(x, y, width, height), k, light);
    }

    private void Render(bool force)
    {
        if (Handle == IntPtr.Zero) return;
        Layout layout = ComputeLayout();
        string signature = string.Join("|", layout.Bounds, layout.Scale, layout.Light, hover, pressed, dragging, state, session, week);
        if (!force && signature == lastSignature) return;
        lastSignature = signature;
        scale = layout.Scale;

        using Bitmap bitmap = Draw(layout);
        Native.SetWindowPos(Handle, embedded ? Native.HWND_TOP : Native.HWND_TOPMOST,
            layout.Bounds.X, layout.Bounds.Y, layout.Bounds.Width, layout.Bounds.Height,
            Native.SWP_NOACTIVATE | Native.SWP_SHOWWINDOW);

        if (!Present(bitmap) && embedded)
        {
            // This Windows build won't show a see-through window inside the taskbar: float instead.
            embedFailed = true;
            Attach();
        }
    }

    private bool ShowsNumbers => state == WidgetState.Ok && (session != null || week != null);

    private string StatusText => state switch
    {
        WidgetState.SignedOut => "Sign in to Claude",
        WidgetState.Error => "Can't refresh",
        _ => "Loading…",
    };

    private static Font LabelFont(float k) => new(Theme.FontFamilyName, LabelPx * k, FontStyle.Regular, GraphicsUnit.Pixel);
    private static Font ValueFont(float k) => new(Theme.FontFamilyName, ValuePx * k, FontStyle.Bold, GraphicsUnit.Pixel);
    private static Font NoteFont(float k, NoteTone tone) =>
        new(Theme.FontFamilyName, LabelPx * k, tone == NoteTone.Muted ? FontStyle.Regular : FontStyle.Bold, GraphicsUnit.Pixel);

    private const TextFormatFlags TextFlags = TextFormatFlags.NoPadding | TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix;

    private static float Measure(Graphics g, string text, Font font) =>
        text.Length == 0 ? 0 : TextRenderer.MeasureText(g, text, font, Size.Empty, TextFlags).Width;

    /// Draws text with Windows' own font rasteriser (hinted and snapped to whole pixels, like
    /// the rest of the taskbar) and then tints it. ClearType can't be used on a see-through
    /// window, so the text is first rendered as a grayscale coverage mask.
    private static void DrawCrispText(Graphics target, string text, Font font, Color color, RectangleF box, bool alignRight)
    {
        if (text.Length == 0) return;
        Size size = TextRenderer.MeasureText(text, font, Size.Empty, TextFlags);
        if (size.Width <= 0 || size.Height <= 0) return;
        int w = size.Width + 2, h = size.Height + 2;

        using var mask = new Bitmap(w, h, PixelFormat.Format32bppRgb);
        using (Graphics mg = Graphics.FromImage(mask))
        {
            mg.Clear(Color.Black);
            mg.TextRenderingHint = TextRenderingHint.AntiAliasGridFit; // grayscale smoothing, not ClearType
            TextRenderer.DrawText(mg, text, font, new Point(1, 1), Color.White, Color.Black, TextFlags);
        }

        using var tinted = new Bitmap(w, h, PixelFormat.Format32bppArgb);
        var area = new Rectangle(0, 0, w, h);
        BitmapData source = mask.LockBits(area, ImageLockMode.ReadOnly, PixelFormat.Format32bppRgb);
        BitmapData dest = tinted.LockBits(area, ImageLockMode.WriteOnly, PixelFormat.Format32bppArgb);
        try
        {
            var inBytes = new byte[source.Stride * h];
            var outBytes = new byte[dest.Stride * h];
            Marshal.Copy(source.Scan0, inBytes, 0, inBytes.Length);
            for (int y = 0; y < h; y++)
            {
                for (int x = 0; x < w; x++)
                {
                    int si = y * source.Stride + x * 4, di = y * dest.Stride + x * 4;
                    int coverage = Math.Max(inBytes[si], Math.Max(inBytes[si + 1], inBytes[si + 2]));
                    outBytes[di] = color.B;
                    outBytes[di + 1] = color.G;
                    outBytes[di + 2] = color.R;
                    outBytes[di + 3] = (byte)(coverage * color.A / 255);
                }
            }
            Marshal.Copy(outBytes, 0, dest.Scan0, outBytes.Length);
        }
        finally
        {
            mask.UnlockBits(source);
            tinted.UnlockBits(dest);
        }

        int left = (int)Math.Round(alignRight ? box.Right - size.Width : box.Left) - 1;
        int top = (int)Math.Round(box.Top + (box.Height - size.Height) / 2f) - 1;
        GraphicsState saved = target.Save();
        target.PixelOffsetMode = PixelOffsetMode.Default;
        target.InterpolationMode = InterpolationMode.NearestNeighbor;
        target.DrawImage(tinted, new Rectangle(left, top, w, h), 0, 0, w, h, GraphicsUnit.Pixel);
        target.Restore(saved);
    }

    private readonly record struct Columns(float Label, float Value, float Reset, float Note);

    private Columns MeasureColumns(Graphics g, float k)
    {
        using Font label = LabelFont(k), value = ValueFont(k);
        float note = 0, reset = 0;
        foreach (WidgetRow? row in new[] { session, week })
        {
            if (row == null) continue;
            using Font noteFont = NoteFont(k, row.Tone);
            note = Math.Max(note, Measure(g, row.Note, noteFont));
            reset = Math.Max(reset, Measure(g, row.Reset, label));
        }
        return new Columns(
            Math.Max(Measure(g, "5h", label), Measure(g, "7d", label)),
            Measure(g, "100%", value),
            reset,
            note);
    }

    private float ContentWidth(float k)
    {
        using var probe = new Bitmap(1, 1);
        using Graphics g = Graphics.FromImage(probe);
        if (!ShowsNumbers)
        {
            using Font label = LabelFont(k);
            return (Pad + Pad) * k + Measure(g, StatusText, label);
        }
        Columns c = MeasureColumns(g, k);
        float noteColumn = c.Note > 0 ? ResetGap * k + c.Note : 0;
        return Pad * k + c.Label + LabelGap * k + c.Value + ValueGap * k + BarWidth * k + NoteGap * k + c.Reset + noteColumn + Pad * k;
    }

    private Bitmap Draw(Layout layout)
    {
        float k = layout.Scale;
        int w = Math.Max(layout.Bounds.Width, 1), h = Math.Max(layout.Bounds.Height, 1);
        bool light = layout.Light;
        // Only the bars and the percentages are colour-coded; all other text is plain white
        // (near-black on a light taskbar), like the clock, so it's easy to read.
        var palette = new WidgetPalette(
            Text: light ? Color.FromArgb(20, 20, 20) : Color.White,
            Track: light ? Color.FromArgb(46, 0, 0, 0) : Color.FromArgb(72, 255, 255, 255),
            Tick: light ? Color.FromArgb(30, 30, 30) : Color.White,
            Light: light);

        var bitmap = new Bitmap(w, h, PixelFormat.Format32bppArgb);
        using Graphics g = Graphics.FromImage(bitmap);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.PixelOffsetMode = PixelOffsetMode.HighQuality;
        g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
        g.Clear(Color.FromArgb(1, 0, 0, 0)); // practically invisible, but keeps the whole widget clickable

        if (!embedded)
        {
            using GraphicsPath card = Shapes.Rounded(new RectangleF(0.5f, 0.5f, w - 1, h - 1), 8 * k);
            using var fill = new SolidBrush(light ? Color.FromArgb(248, 249, 249, 249) : Color.FromArgb(245, 38, 38, 38));
            using var edge = new Pen(light ? Color.FromArgb(40, 0, 0, 0) : Color.FromArgb(40, 255, 255, 255), 1f);
            g.FillPath(fill, card);
            g.DrawPath(edge, card);
        }
        if (hover || pressed)
        {
            int alpha = pressed ? 30 : 20;
            using GraphicsPath glow = Shapes.Rounded(new RectangleF(2 * k, 4 * k, w - 4 * k, h - 8 * k), 5 * k);
            using var brush = new SolidBrush(light ? Color.FromArgb(alpha, 0, 0, 0) : Color.FromArgb(alpha + 4, 255, 255, 255));
            g.FillPath(brush, glow);
        }

        float cy = h / 2f;
        if (!ShowsNumbers)
        {
            using Font label = LabelFont(k);
            DrawCrispText(g, StatusText, label, palette.Text, new RectangleF(Pad * k, 0, w - Pad * k, h), alignRight: false);
            return bitmap;
        }

        Columns columns = MeasureColumns(g, k);
        float row = RowHeight * k;
        DrawRow(g, "5h", session, cy - row / 2f, columns, k, palette);
        DrawRow(g, "7d", week, cy + row / 2f, columns, k, palette);
        return bitmap;
    }

    private readonly record struct WidgetPalette(Color Text, Color Track, Color Tick, bool Light);

    private static void DrawRow(Graphics g, string name, WidgetRow? data, float centerY, Columns columns, float k, WidgetPalette p)
    {
        float rowHeight = RowHeight * k;
        var line = new RectangleF(0, centerY - rowHeight / 2f, 0, rowHeight);
        using Font labelFont = LabelFont(k), valueFont = ValueFont(k);

        float x = Pad * k;
        DrawCrispText(g, name, labelFont, p.Text, new RectangleF(x, line.Y, columns.Label, rowHeight), alignRight: false);
        x += columns.Label + LabelGap * k;

        Color color = data != null ? Theme.BandColor(Usage.BandFor(data.Percent), p.Light) : p.Text;
        string value = data != null ? $"{Math.Clamp(Usage.Shown(data.Percent), 0, 100)}%" : "–";
        DrawCrispText(g, value, valueFont, color, new RectangleF(x, line.Y, columns.Value, rowHeight), alignRight: true);
        x += columns.Value + ValueGap * k;

        // Bar = how much is used. Tick = how much of the window has passed.
        float barHeight = BarHeight * k;
        var bar = new RectangleF(x, centerY - barHeight / 2f, BarWidth * k, barHeight);
        using (GraphicsPath trackPath = Shapes.Rounded(bar, barHeight / 2f))
        using (var trackBrush = new SolidBrush(p.Track))
        {
            g.FillPath(trackBrush, trackPath);
        }
        if (data != null && data.Percent > 0)
        {
            float fraction = (float)Math.Clamp(data.Percent / 100, 0, 1);
            var filled = new RectangleF(bar.X, bar.Y, Math.Max(bar.Width * fraction, barHeight), barHeight);
            using GraphicsPath fillPath = Shapes.Rounded(filled, barHeight / 2f);
            using var fillBrush = new SolidBrush(color);
            g.FillPath(fillBrush, fillPath);
        }
        if (data?.TimeFraction is double t)
        {
            float tickX = bar.X + bar.Width * (float)Math.Clamp(t, 0, 1);
            var tick = new RectangleF(tickX - TickWidth * k / 2f, centerY - TickHeight * k / 2f, TickWidth * k, TickHeight * k);
            using GraphicsPath tickPath = Shapes.Rounded(tick, TickWidth * k / 2f);
            using var tickBrush = new SolidBrush(p.Tick);
            g.FillPath(tickBrush, tickPath);
        }
        x += bar.Width + NoteGap * k;

        if (columns.Reset > 0)
        {
            if (data != null && data.Reset.Length > 0)
                DrawCrispText(g, data.Reset, labelFont, p.Text, new RectangleF(x, line.Y, columns.Reset, rowHeight), alignRight: false);
            x += columns.Reset + ResetGap * k;
        }

        if (data != null && data.Note.Length > 0)
        {
            using Font noteFont = NoteFont(k, data.Tone);
            DrawCrispText(g, data.Note, noteFont, p.Text, new RectangleF(x, line.Y, columns.Note, rowHeight), alignRight: false);
        }
    }

    /// Hands the finished picture (with its transparency) to Windows.
    private bool Present(Bitmap bitmap)
    {
        IntPtr screen = Native.GetDC(IntPtr.Zero);
        IntPtr memory = Native.CreateCompatibleDC(screen);
        IntPtr hBitmap = bitmap.GetHbitmap(Color.FromArgb(0));
        IntPtr previous = Native.SelectObject(memory, hBitmap);
        try
        {
            var size = new Native.SIZE(bitmap.Width, bitmap.Height);
            var source = new Native.POINT(0, 0);
            var blend = new Native.BLENDFUNCTION { BlendOp = 0, BlendFlags = 0, SourceConstantAlpha = 255, AlphaFormat = 1 };
            return Native.UpdateLayeredWindow(Handle, screen, IntPtr.Zero, ref size, memory, ref source, 0, ref blend, Native.ULW_ALPHA);
        }
        finally
        {
            Native.SelectObject(memory, previous);
            Native.DeleteObject(hBitmap);
            Native.DeleteDC(memory);
            Native.ReleaseDC(IntPtr.Zero, screen);
        }
    }

    // MARK: Mouse: click opens the panel, right-click opens the menu, drag moves it

    protected override void WndProc(ref Message m)
    {
        switch (m.Msg)
        {
            case Native.WM_NCHITTEST:
                m.Result = (IntPtr)Native.HTCLIENT;
                return;
            case Native.WM_MOUSEACTIVATE:
                m.Result = (IntPtr)Native.MA_NOACTIVATE;
                return;
            case Native.WM_SETCURSOR:
                Cursor.Current = dragging ? (embedded ? Cursors.SizeWE : Cursors.SizeAll) : Cursors.Default;
                m.Result = (IntPtr)1;
                return;
            case Native.WM_MOUSEMOVE:
                OnMouseMove();
                return;
            case Native.WM_LBUTTONDOWN:
                pressed = true;
                dragging = false;
                pressCursor = Cursor.Position;
                pressBounds = ScreenBounds;
                Native.SetCapture(Handle);
                Render(force: false);
                return;
            case Native.WM_LBUTTONUP:
            {
                bool wasPressed = pressed, wasDragging = dragging;
                pressed = false;
                dragging = false;
                Native.ReleaseCapture();
                Render(force: false);
                if (wasDragging) settings.Save();
                else if (wasPressed) Clicked?.Invoke(this, EventArgs.Empty);
                return;
            }
            case Native.WM_RBUTTONUP:
                RightClicked?.Invoke(this, EventArgs.Empty);
                return;
            case Native.WM_MOUSELEAVE:
                trackingLeave = false;
                hover = false;
                Render(force: false);
                return;
            case Native.WM_CAPTURECHANGED:
                if (m.LParam != Handle && (pressed || dragging))
                {
                    if (dragging) settings.Save();
                    pressed = false;
                    dragging = false;
                    Render(force: false);
                }
                break;
        }
        base.WndProc(ref m);
    }

    private void OnMouseMove()
    {
        if (!trackingLeave)
        {
            var track = new Native.TRACKMOUSEEVENT
            {
                cbSize = (uint)Marshal.SizeOf<Native.TRACKMOUSEEVENT>(),
                dwFlags = Native.TME_LEAVE,
                hwndTrack = Handle,
            };
            trackingLeave = Native.TrackMouseEvent(ref track);
        }
        hover = true;

        if (pressed)
        {
            Point now = Cursor.Position;
            int dx = now.X - pressCursor.X, dy = now.Y - pressCursor.Y;
            if (!dragging && Math.Abs(dx) + Math.Abs(dy) > 6 * scale) dragging = true;
            if (dragging) DragBy(dx, dy);
        }
        Render(force: false);
    }

    private void DragBy(int dx, int dy)
    {
        if (embedded && Native.GetWindowRect(taskbar, out Native.RECT tr))
        {
            int right = pressBounds.Right + dx;
            settings.WidgetOffset = Math.Max(0, (int)Math.Round((tr.Right - right) / scale));
        }
        else
        {
            settings.FloatX = pressBounds.X + dx;
            settings.FloatY = pressBounds.Y + dy;
        }
    }
}
