using System.Drawing;
using System.Windows.Forms;

namespace ComicPos.Web.Services;

// The Comic POS icon in the Windows notification area (2026-12-15), behind the
// "show hidden icons" arrow: a release has no console window, so this is how
// the store opens the app again or stops the server without Task Manager.
// Windows Forms needs its own STA thread with a message loop; the web server
// keeps running on its own threads.
public static class TrayIcon
{
    public static void Start(string url, Action openBrowser, IHostApplicationLifetime lifetime)
    {
        var thread = new Thread(() =>
        {
            using var menu = new ContextMenuStrip();
            using var icon = new NotifyIcon
            {
                Icon = LoadIcon(),
                Text = $"Comic POS - {url}",
                ContextMenuStrip = menu,
            };
            var loop = new ApplicationContext();
            menu.Items.Add("Open Comic POS", null, (_, _) => openBrowser());
            menu.Items.Add(new ToolStripSeparator());
            menu.Items.Add("Close Comic POS (stops the server)", null, (_, _) => lifetime.StopApplication());
            icon.DoubleClick += (_, _) => openBrowser();
            icon.Visible = true;

            // Creating the menu installed this thread's WinForms context: the
            // server stopping (from here, Ctrl+C or Windows) ends the loop on it.
            var ui = SynchronizationContext.Current!;
            using var stopping = lifetime.ApplicationStopping.Register(() => ui.Post(_ => loop.ExitThread(), null));
            Application.Run(loop);
            icon.Visible = false; // otherwise a dead icon stays until the mouse passes over it
        })
        { IsBackground = true, Name = "Tray icon" };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
    }

    // The exe's own icon (app.ico, set as ApplicationIcon).
    private static Icon LoadIcon()
    {
        try { if (Environment.ProcessPath is { } exe && Icon.ExtractAssociatedIcon(exe) is { } own) return own; }
        catch { }
        return SystemIcons.Application;
    }
}
