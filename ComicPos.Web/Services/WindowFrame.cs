using System.Runtime.InteropServices;
using System.Text;

namespace ComicPos.Web.Services;

// Colors the title bar of the app window to match the page (2027-01-01 request:
// "get rid of this white bar on top"). The bar belongs to Windows, not to the
// page, so no CSS reaches it, and Edge only follows <meta name="theme-color">
// for *installed* apps, not for the --app= window OpenBrowser opens. The server
// runs on the same PC as that window, so it asks Windows (DWM, the part that
// draws window frames) to change the color instead.
//
// How it finds the window: site.js replaces the title with BlankTitle, which
// looks empty but is a pattern no other window uses.
public static class WindowFrame
{
    // Three "braille blank" characters. Must match BLANK in site.js.
    public const string BlankTitle = "\u2800\u2800\u2800";

    private const int UseDarkMode = 20;   // DWMWA_USE_IMMERSIVE_DARK_MODE: Windows 10 2004+ and 11
    private const int CaptionColor = 35;  // DWMWA_CAPTION_COLOR: Windows 11 only; 10 ignores it

    /// <summary>"0b0f17" (RRGGBB, no #) to its parts; false for anything else.</summary>
    public static bool TryParseColor(string? hex, out int r, out int g, out int b)
    {
        r = g = b = 0;
        if (hex is not { Length: 6 } || !hex.All(char.IsAsciiHexDigit)) return false;
        r = Convert.ToInt32(hex[..2], 16);
        g = Convert.ToInt32(hex[2..4], 16);
        b = Convert.ToInt32(hex[4..], 16);
        return true;
    }

    public static async Task PaintAsync(int r, int g, int b)
    {
        // Edge passes a new page title on to Windows a moment later, so the
        // window may not be findable yet: look a few times.
        foreach (var wait in new[] { 0, 250, 750, 1500 })
        {
            await Task.Delay(wait);
            Paint(r, g, b);
        }
    }

    private static void Paint(int r, int g, int b)
    {
        // Dark mode makes the minimize/close buttons light. On Windows 10 it is
        // also all we get: a near-black bar rather than the exact color.
        var dark = (r * 299 + g * 587 + b * 114) / 1000 < 128 ? 1 : 0;
        var color = r | (g << 8) | (b << 16); // Windows wants BBGGRR, not RRGGBB

        EnumWindows((window, _) =>
        {
            if (!IsWindowVisible(window) || !IsOurs(window)) return true;
            DwmSetWindowAttribute(window, UseDarkMode, ref dark, sizeof(int));
            DwmSetWindowAttribute(window, CaptionColor, ref color, sizeof(int));
            // Redraw the frame now; Windows 10 otherwise waits for the next click.
            // Flags: keep size, position, stacking and focus; frame changed; don't wait for Edge.
            SetWindowPos(window, 0, 0, 0, 0, 0, 0x0001 | 0x0002 | 0x0004 | 0x0010 | 0x0020 | 0x4000);
            return true; // keep going: there can be more than one Comic POS window
        }, 0);
    }

    private static bool IsOurs(nint window)
    {
        var text = new StringBuilder(64);
        GetWindowText(window, text, text.Capacity);
        if (!text.ToString().StartsWith(BlankTitle, StringComparison.Ordinal)) return false;
        GetClassName(window, text, text.Capacity);
        return text.ToString().StartsWith("Chrome_WidgetWin", StringComparison.Ordinal); // Edge and Chrome windows
    }

    private delegate bool EnumWindowsCallback(nint window, nint param);

    [DllImport("user32.dll")] private static extern bool EnumWindows(EnumWindowsCallback callback, nint param);
    [DllImport("user32.dll")] private static extern bool IsWindowVisible(nint window);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetWindowText(nint window, StringBuilder text, int max);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetClassName(nint window, StringBuilder text, int max);
    [DllImport("user32.dll")] private static extern bool SetWindowPos(nint window, nint after, int x, int y, int width, int height, uint flags);
    [DllImport("dwmapi.dll")] private static extern int DwmSetWindowAttribute(nint window, int attribute, ref int value, int size);
}
