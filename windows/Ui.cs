using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;
using Microsoft.Win32;

namespace UsageBarForClaude;

internal static class AppIcon
{
    private static Icon? cached;

    /// The icon embedded in the exe (app.ico), for windows and dialogs.
    public static Icon? Get()
    {
        if (cached != null) return cached;
        try
        {
            if (Environment.ProcessPath is string path) cached = Icon.ExtractAssociatedIcon(path);
        }
        catch
        {
            cached = null;
        }
        return cached;
    }
}

/// <summary>Light/dark settings and the system font.</summary>
internal static class Theme
{
    private const string PersonalizeKey = @"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize";
    private static string? fontFamily;

    /// "Segoe UI Variable Text" on Windows 11, "Segoe UI" otherwise.
    public static string FontFamilyName
    {
        get
        {
            if (fontFamily != null) return fontFamily;
            try
            {
                using var family = new FontFamily("Segoe UI Variable Text");
                fontFamily = family.Name;
            }
            catch (ArgumentException)
            {
                fontFamily = "Segoe UI";
            }
            return fontFamily;
        }
    }

    /// Settings > Personalization > Colors > "Choose your default Windows mode".
    public static bool TaskbarIsLight() => ReadFlag("SystemUsesLightTheme", fallback: false);

    /// Settings > Personalization > Colors > "Choose your default app mode".
    public static bool AppsAreLight() => ReadFlag("AppsUseLightTheme", fallback: true);

    /// Band colour that reads well on a light or a dark background.
    public static Color BandColor(Band band, bool lightBackground) => lightBackground ? Usage.Deep(band) : Usage.Bright(band);

    private static bool ReadFlag(string name, bool fallback)
    {
        try
        {
            using RegistryKey? key = Registry.CurrentUser.OpenSubKey(PersonalizeKey);
            return key?.GetValue(name) is int value ? value == 1 : fallback;
        }
        catch
        {
            return fallback;
        }
    }
}

internal static class Shapes
{
    public static GraphicsPath Rounded(RectangleF r, float radius)
    {
        var path = new GraphicsPath();
        float d = Math.Min(radius * 2, Math.Min(r.Width, r.Height));
        if (d <= 0)
        {
            path.AddRectangle(r);
            return path;
        }
        path.AddArc(r.X, r.Y, d, d, 180, 90);
        path.AddArc(r.Right - d, r.Y, d, d, 270, 90);
        path.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
        path.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
        path.CloseFigure();
        return path;
    }
}

/// <summary>Asks for the sessionKey cookie value, for when the normal sign-in won't work.</summary>
internal sealed class SessionKeyDialog : Form
{
    private readonly TextBox box = new() { UseSystemPasswordChar = true };

    public string SessionKey => box.Text;

    public SessionKeyDialog()
    {
        Text = "Sign in with a session key";
        Icon = AppIcon.Get();
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = false;
        MinimizeBox = false;
        StartPosition = FormStartPosition.CenterScreen;
        TopMost = true;
        AutoScaleDimensions = new SizeF(96f, 96f);
        AutoScaleMode = AutoScaleMode.Dpi;
        ClientSize = new Size(440, 172);

        var label = new Label
        {
            Text = "Paste the value of the sessionKey cookie from claude.ai " +
                   "(in your browser: Developer Tools > Application > Cookies > https://claude.ai). " +
                   "It is kept only in this app's own web data on this PC.",
            Location = new Point(12, 12),
            Size = new Size(416, 62),
        };
        box.Location = new Point(12, 82);
        box.Size = new Size(416, 24);

        var ok = new Button { Text = "Sign in", DialogResult = DialogResult.OK, Location = new Point(262, 126), Size = new Size(80, 30) };
        var cancel = new Button { Text = "Cancel", DialogResult = DialogResult.Cancel, Location = new Point(348, 126), Size = new Size(80, 30) };
        AcceptButton = ok;
        CancelButton = cancel;
        Controls.AddRange(new Control[] { label, box, ok, cancel });
    }
}
