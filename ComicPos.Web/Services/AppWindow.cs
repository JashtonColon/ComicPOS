using System.Drawing;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Windows.Forms;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.WinForms;

namespace ComicPos.Web.Services;

// Comic POS's own window (2027-01-01: "get rid of this white bar on top").
//
// It used to be an Edge window (msedge --app=). Edge paints its own title bar
// over the Windows one and has no way to be told a color for it, so the bar
// stayed white. WebView2 is the same Edge engine as a control inside a window
// WE own, so the bar is ours to color. The page inside is exactly the same.
//
// Like the tray icon, the window gets its own STA thread with a message loop
// (Windows Forms needs one). Closing it leaves the server running; the tray
// icon or the shortcut opens it again.
public static class AppWindow
{
    private static readonly object Gate = new();
    private static WindowForm? _open;

    public static bool IsOpen { get { lock (Gate) return _open != null; } }

    /// <summary>Opens the window, or brings the one already open to the front.
    /// False when this PC has no WebView2, which comes with Windows 11 and with
    /// Edge updates on 10: the caller then uses the browser.</summary>
    public static bool Show(string url, IHostApplicationLifetime lifetime)
    {
        try { CoreWebView2Environment.GetAvailableBrowserVersionString(); }
        catch (Exception ex) { Console.WriteLine($"No WebView2 ({ex.Message})."); return false; }

        lock (Gate)
        {
            if (_open != null) { _open.OnItsThread(_open.BringForward); return true; }
            var ready = new ManualResetEventSlim();
            var thread = new Thread(() =>
            {
                using var form = new WindowForm(url);
                _ = form.Handle; // created now, so OnItsThread works from here on
                _open = form;    // Show holds the lock until ready.Set()
                form.FormClosed += (_, _) => { lock (Gate) _open = null; };
                using var stopping = lifetime.ApplicationStopping.Register(() => form.OnItsThread(form.Close));
                ready.Set();
                Application.Run(form);
            })
            { IsBackground = true, Name = "App window" };
            thread.SetApartmentState(ApartmentState.STA);
            thread.Start();
            ready.Wait(TimeSpan.FromSeconds(10));
            return true;
        }
    }

    private sealed class WindowForm : Form
    {
        // Not in the store's data folder: that can be moved to another drive
        // while Comic POS runs, and the browser engine keeps its files open.
        private static readonly string Folder = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "ComicPos-Window");
        private static readonly string PlaceFile = Path.Combine(Folder, "window.json");
        private static readonly Color DarkPage = Color.FromArgb(0x0b, 0x0f, 0x17); // --bg in app.css

        private readonly string _url;
        private readonly WebView2 _web = new() { Dock = DockStyle.Fill, DefaultBackgroundColor = DarkPage };
        private FormWindowState _beforeFullScreen;
        private bool _fullScreen;

        public WindowForm(string url)
        {
            _url = url;
            Text = "Comic POS"; // for the taskbar and Alt+Tab; the bar itself hides it (OnHandleCreated)
            BackColor = DarkPage; // no white flash before the page shows
            MinimumSize = new Size(480, 360);
            try { if (Environment.ProcessPath is { } exe) Icon = Icon.ExtractAssociatedIcon(exe); } catch { }
            RestorePlace();
            Controls.Add(_web);
            _web.KeyDown += (_, e) => { if (e.KeyCode == Keys.F11) { e.Handled = true; ToggleFullScreen(); } };
            ColorBar(DarkPage);
        }

        // A plain bar: no title and no logo in the corner (2027-01-01). Asked of Windows
        // rather than left empty, so the taskbar and Alt+Tab still show both.
        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            var plain = new BarOptions { Flags = 0x1 | 0x2, Mask = 0x1 | 0x2 }; // WTNCA_NODRAWCAPTION, WTNCA_NODRAWICON
            SetWindowThemeAttribute(Handle, 1, ref plain, Marshal.SizeOf<BarOptions>()); // WTA_NONCLIENT
        }

        protected override async void OnLoad(EventArgs e)
        {
            base.OnLoad(e);
            try
            {
                await _web.EnsureCoreWebView2Async(await CoreWebView2Environment.CreateAsync(userDataFolder: Folder));
                var core = _web.CoreWebView2;
                core.Settings.IsStatusBarEnabled = false; // link addresses in the corner
                core.WebMessageReceived += (_, m) => OnPageMessage(m);
                core.FaviconChanged += (_, _) => UseStoreIcon();
                // Anything that isn't Comic POS opens in the normal browser, not in the register's window.
                core.NewWindowRequested += (_, n) => { n.Handled = true; OpenOutside(n.Uri); };
                core.NavigationStarting += (_, n) => { if (!IsOurs(n.Uri)) { n.Cancel = true; OpenOutside(n.Uri); } };
                core.ProcessFailed += (_, f) =>
                {
                    Console.Error.WriteLine($"App window: {f.ProcessFailedKind}");
                    // The page crashed: load it again. The whole engine died: close, so it can be opened fresh.
                    if (f.ProcessFailedKind == CoreWebView2ProcessFailedKind.RenderProcessExited) OnItsThread(_web.Reload);
                    else if (f.ProcessFailedKind == CoreWebView2ProcessFailedKind.BrowserProcessExited) OnItsThread(Close);
                };
                core.Navigate(_url);
            }
            catch (Exception ex) when (!IsDisposed)
            {
                Console.Error.WriteLine($"App window failed, using the browser: {ex}");
                OpenOutside(_url);
                Close();
            }
            catch (Exception) { /* closed while it was still starting */ }
        }

        // site.js sends "bar:0b0f17", the page's background, on load and on a theme change.
        private void OnPageMessage(CoreWebView2WebMessageReceivedEventArgs m)
        {
            string text;
            try { text = m.TryGetWebMessageAsString(); } catch (ArgumentException) { return; }
            if (text is not { Length: 10 } || !text.StartsWith("bar:", StringComparison.Ordinal)) return;
            if (!int.TryParse(text.AsSpan(4), System.Globalization.NumberStyles.AllowHexSpecifier, null, out var rgb)) return;
            ColorBar(Color.FromArgb(rgb >> 16, (rgb >> 8) & 0xff, rgb & 0xff));
        }

        private void ColorBar(Color color)
        {
            BackColor = color;
            // Dark mode makes the minimize/close buttons light. On Windows 10 it is also
            // all there is: a black bar (or a white one) instead of the exact color.
            var dark = color.GetBrightness() < 0.5f ? 1 : 0;
            var bgr = ColorTranslator.ToWin32(color); // Windows wants BBGGRR, not RRGGBB
            DwmSetWindowAttribute(Handle, 20, ref dark, sizeof(int)); // DWMWA_USE_IMMERSIVE_DARK_MODE
            DwmSetWindowAttribute(Handle, 35, ref bgr, sizeof(int));  // DWMWA_CAPTION_COLOR (Windows 11)
        }

        // The store's logo from Settings on the taskbar, the same picture a browser tab shows.
        private async void UseStoreIcon()
        {
            try
            {
                using var png = await _web.CoreWebView2.GetFaviconAsync(CoreWebView2FaviconImageFormat.Png);
                if (png is not { Length: > 0 }) return;
                using var picture = new Bitmap(png);
                Icon = Icon.FromHandle(picture.GetHicon()); // lives as long as the window, so never freed early
            }
            catch (Exception ex) { Console.WriteLine($"Window icon skipped: {ex.Message}"); }
        }

        // F11, as Edge had it.
        private void ToggleFullScreen()
        {
            _fullScreen = !_fullScreen;
            if (_fullScreen) _beforeFullScreen = WindowState;
            // Through Normal: a window already maximized would keep its size and not cover the taskbar.
            WindowState = FormWindowState.Normal;
            FormBorderStyle = _fullScreen ? FormBorderStyle.None : FormBorderStyle.Sizable;
            WindowState = _fullScreen ? FormWindowState.Maximized : _beforeFullScreen;
        }

        public void BringForward()
        {
            if (WindowState == FormWindowState.Minimized) ShowWindow(Handle, 9); // SW_RESTORE: back to how it was, maximized too
            Activate();
        }

        public void OnItsThread(Action action)
        {
            try { if (!IsDisposed) BeginInvoke(action); }
            catch (InvalidOperationException) { /* closed in the meantime */ }
        }

        // Same place and size as last time; the first time it fills the screen.
        private sealed record Place(int X, int Y, int Width, int Height, bool Maximized);

        private void RestorePlace()
        {
            Size = new Size(1200, 800);
            StartPosition = FormStartPosition.CenterScreen;
            WindowState = FormWindowState.Maximized;
            try
            {
                if (!File.Exists(PlaceFile) || JsonSerializer.Deserialize<Place>(File.ReadAllText(PlaceFile)) is not { } p) return;
                var bounds = new Rectangle(p.X, p.Y, p.Width, p.Height);
                // A monitor that is gone would leave the window where nobody can see it.
                if (Screen.AllScreens.Any(s => s.WorkingArea.Contains(new Point(bounds.X + bounds.Width / 2, bounds.Y + 10))))
                {
                    StartPosition = FormStartPosition.Manual;
                    Bounds = bounds;
                }
                WindowState = p.Maximized ? FormWindowState.Maximized : FormWindowState.Normal;
            }
            catch (Exception ex) { Console.WriteLine($"Window place skipped: {ex.Message}"); }
        }

        protected override void OnFormClosing(FormClosingEventArgs e)
        {
            base.OnFormClosing(e);
            try
            {
                var b = WindowState == FormWindowState.Normal ? Bounds : RestoreBounds;
                var maximized = _fullScreen ? _beforeFullScreen == FormWindowState.Maximized : WindowState != FormWindowState.Normal;
                Directory.CreateDirectory(Folder);
                File.WriteAllText(PlaceFile, JsonSerializer.Serialize(new Place(b.X, b.Y, b.Width, b.Height, maximized)));
            }
            catch (Exception ex) { Console.WriteLine($"Window place not saved: {ex.Message}"); }
        }

        private bool IsOurs(string address) =>
            address.StartsWith(_url, StringComparison.OrdinalIgnoreCase)
            || address.StartsWith("about:", StringComparison.OrdinalIgnoreCase)
            || address.StartsWith("blob:" + _url, StringComparison.OrdinalIgnoreCase); // the CSV download

        private static void OpenOutside(string address)
        {
            // Web addresses only: never let a page start a program through Windows.
            if (!Uri.TryCreate(address, UriKind.Absolute, out var uri) || uri.Scheme is not ("http" or "https")) return;
            try { System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(uri.AbsoluteUri) { UseShellExecute = true }); }
            catch (Exception ex) { Console.WriteLine($"Open {uri} in a browser ({ex.Message})."); }
        }

        private struct BarOptions { public uint Flags; public uint Mask; } // WTA_OPTIONS
        [DllImport("uxtheme.dll")] private static extern int SetWindowThemeAttribute(nint window, int attribute, ref BarOptions options, int size);
        [DllImport("dwmapi.dll")] private static extern int DwmSetWindowAttribute(nint window, int attribute, ref int value, int size);
        [DllImport("user32.dll")] private static extern bool ShowWindow(nint window, int command);
    }

    // Windows only lets the program the person just clicked take the front. A second
    // double-click starts a second copy, which passes that right on to the first.
    public static void LetOthersComeForward() => AllowSetForegroundWindow(-1);
    [DllImport("user32.dll")] private static extern bool AllowSetForegroundWindow(int processId);
}
