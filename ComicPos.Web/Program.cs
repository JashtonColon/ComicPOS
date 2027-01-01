using ComicPos.Core.Services;
using ComicPos.Data;
using ComicPos.Web.Components;
using ComicPos.Web.Services;
using Microsoft.AspNetCore.Server.Kestrel.Core;
using Microsoft.EntityFrameworkCore;

// Before any window exists (app window, tray menu): draw at the screen's real
// resolution. Without it Windows stretches the window and the page is blurry.
System.Windows.Forms.Application.SetHighDpiMode(System.Windows.Forms.HighDpiMode.PerMonitorV2);

// COMICPOS_PORT lets a second copy run beside the store's (e.g. against a
// test data folder via COMICPOS_DATA_DIR); the store's own stays on 5080.
var port = int.TryParse(Environment.GetEnvironmentVariable("COMICPOS_PORT"), out var p) ? p : 5080;

// Releases are one ComicPos.Web.exe with .NET packed inside (2026-12-04: the
// zip's hundreds of loose DLLs "clog everything up"). An install updated from
// an older many-file version still has those next to the exe; move them out
// of the way, into the data folder - not deleted. Before the web host is built,
// which loads some of them (msquic.dll); never while another copy is running.
if (string.IsNullOrEmpty(typeof(Program).Assembly.Location) && PortIsFree(port)) MoveOldAppFiles();

// Content root = the exe's own folder, not whatever folder it was started
// from: a release started from a desktop shortcut or Windows startup would
// otherwise look for wwwroot in the wrong place and serve a page with no
// styles or scripts.
var builder = WebApplication.CreateBuilder(new WebApplicationOptions { Args = args, ContentRootPath = AppContext.BaseDirectory });

var storeUrl = $"http://localhost:{port}/";
// The release is started by double-clicking ComicPos.Web.exe; opening the
// browser for the person is what makes that feel like an app. Never in
// Development (dotnet run) - the developer has their own tab open.
var openBrowser = !builder.Environment.IsDevelopment() && Environment.GetEnvironmentVariable("COMICPOS_NO_BROWSER") != "1";

// Already running (a second double-click, or it starts with Windows): just
// show it instead of failing with "address already in use".
if (!PortIsFree(port))
{
    Console.WriteLine($"Comic POS is already running - opening {storeUrl}");
    if (openBrowser && !await ShowRunningCopy(storeUrl)) OpenBrowser(storeUrl);
    return;
}

#if !DEBUG
// A release has no console window (2026-12-05, see ComicPos.Web.csproj). What it would print goes
// to comicpos-log.txt in the data folder, and a crash opens that file in Notepad
// so a failed start is never silent. After the check above: a second copy must
// not truncate the running one's log.
Directory.CreateDirectory(ComicPos.Core.ComicPosPaths.DataFolder); // a brand-new PC has no data folder yet
var logPath = Path.Combine(ComicPos.Core.ComicPosPaths.DataFolder, "comicpos-log.txt");
var logFile = new StreamWriter(new FileStream(logPath, FileMode.Create, FileAccess.Write, FileShare.ReadWrite)) { AutoFlush = true };
Console.SetOut(logFile);
Console.SetError(logFile);
AppDomain.CurrentDomain.UnhandledException += (_, e) =>
{
    Console.Error.WriteLine(e.ExceptionObject);
    try { System.Diagnostics.Process.Start("notepad.exe", $"\"{logPath}\""); } catch { }
};
// The installed copy only (one exe, real data folder) - not dotnet run or a test copy.
if (string.IsNullOrEmpty(typeof(Program).Assembly.Location) && Environment.GetEnvironmentVariable("COMICPOS_DATA_DIR") is null or "")
    MakeShortcuts();
#endif

// Local-only by default - this is a one-register shop POS, not a public
// site. Pin Kestrel to localhost so it never ends up reachable on the
// shop's Wi-Fi unless someone deliberately changes this later.
builder.WebHost.ConfigureKestrel(options => options.ListenLocalhost(port));

// A register tab is idle and in the background a lot; browsers throttle its
// heartbeat. Give it 5 minutes before the connection counts as dead (the page
// side is set to match in App.razor), and keep a dropped tab's session - and
// so its worker login and cart - for 30 minutes so a reconnect resumes it.
builder.Services.AddRazorComponents()
    .AddInteractiveServerComponents(o => o.DisconnectedCircuitRetentionPeriod = TimeSpan.FromMinutes(30))
    .AddHubOptions(o => { o.ClientTimeoutInterval = TimeSpan.FromMinutes(5); o.KeepAliveInterval = TimeSpan.FromSeconds(15); });

// ComicDbContext.OnConfiguring already points at the same
// %LocalAppData%\ComicPos\comic_pos.db file the WinForms app
// (ComicPos.App) reads and writes, so nothing here needs its own
// connection string - same data, either front end.
// Scoped (one DbContext per request/circuit), not a single shared
// instance like the desktop app used - WinForms only ever had one user
// at a time, but a web app can have more than one browser tab/circuit
// open, and EF Core's DbContext is not safe to share across those.
builder.Services.AddDbContext<ComicDbContext>();

builder.Services.AddScoped<IInventoryService, InventoryService>();
builder.Services.AddScoped<ICheckoutService, CheckoutService>();
builder.Services.AddScoped<ISalesHistoryService, SalesHistoryService>();
builder.Services.AddScoped<ICustomerService, CustomerService>();
builder.Services.AddScoped<IPullListService, PullListService>();
builder.Services.AddScoped<IIssueHoldService, IssueHoldService>();
builder.Services.AddScoped<IAuditLog, AuditLog>();
builder.Services.AddScoped<IImportService, ImportService>();
builder.Services.AddScoped<LocgPullImportService>();
builder.Services.AddScoped<SalesReportService>();
builder.Services.AddScoped<BookkeepingService>();
builder.Services.AddScoped<IFocReportService, FocReportService>();
builder.Services.AddScoped<IDashboardService, DashboardService>();
builder.Services.AddScoped<IBackupService, BackupService>();
builder.Services.AddScoped<IAutoFetchService, AutoFetchService>();
builder.Services.AddScoped<IWorkerService, WorkerService>();
builder.Services.AddScoped<FigureService>();
builder.Services.AddScoped<CatalogDriveService>();

// No DbContext dependency - safe (and cheaper) as singletons.
builder.Services.AddSingleton<IStoreSettingsService, StoreSettingsService>();
builder.Services.AddSingleton<IGcdService, GcdService>();
builder.Services.AddScoped<ComicPos.Web.Services.CurrentWorkerContext>();
builder.Services.AddScoped<Microsoft.AspNetCore.Components.Server.Circuits.CircuitHandler, ComicPos.Web.Services.ConnectionTracker>();
builder.Services.AddScoped<ComicPos.Web.Services.CurrentSaleContext>();
builder.Services.AddScoped<ComicPos.Web.Services.NewBooksStatusContext>();

// Web equivalent of MainForm's hourly maintenance timer - see
// BackgroundJobsService's own header comment for why this runs in its own
// scope instead of borrowing a browser circuit's.
builder.Services.AddHostedService<BackgroundJobsService>();
builder.Services.AddHostedService<LocgFolderWatcher>(); // LOCG Subscriptions dropped in the LOCG Import folder

// Checks GitHub Releases for a newer version and downloads it (UpdateService).
// Stopping waits for open browser tabs to let go, 30 s by default - dead
// time on an update restart. Data writes are already saved per step.
builder.Services.Configure<HostOptions>(o => o.ShutdownTimeout = TimeSpan.FromSeconds(5));
builder.Services.AddSingleton<UpdateService>();
builder.Services.AddSingleton<FullCheckService>(); // 'Check everything' on Repair Catalog
builder.Services.AddHostedService(sp => sp.GetRequiredService<UpdateService>());

var app = builder.Build();

// Same auto-migrate-on-startup behavior as the WinForms app - a shop
// running this for the first time should never have to know what
// "dotnet ef database update" means.
using (var scope = app.Services.CreateScope())
{
    var db = scope.ServiceProvider.GetRequiredService<ComicDbContext>();
    try
    {
        db.Database.Migrate();
    }
    catch (Exception ex)
    {
        Console.Error.WriteLine($"Comic POS could not set up its database and cannot start: {ex.Message}");
        return;
    }

    // No worker is seeded any more: a new install shows the first-run sign-up
    // screen (MainLayout / FirstRunSetup) where the owner picks their own PIN.

    // Data folder copied over from another PC: point the cover pictures at
    // this PC's copy (see DataFolderMove). A no-op on the PC they came from.
    var rebased = DataFolderMove.RebaseCoverPaths(db);
    if (rebased > 0) Console.WriteLine($"Data folder moved: re-pointed {rebased} cover pictures to {ComicPos.Core.ComicPosPaths.DataFolder}.");
    DataFolderMove.RebaseFigurePaths(db);

    // One-time repair for the "wrong era cover" bug fixed 2026-11-21 (see
    // StoreSettings.WrongEraCoverCleanupApplied and AutoFetchService's new
    // IssueDateHint) - clears out covers that already got filled in, but
    // with the wrong decade's image, so the next Re-scan correctly
    // refetches them using each issue's own release date instead of the
    // series' often-wrong StartYear. Runs once per store, ever.
    var storeSettings = scope.ServiceProvider.GetRequiredService<IStoreSettingsService>();
    var settings = storeSettings.Load();
    if (!settings.WrongEraCoverCleanupApplied)
    {
        // Named here on purpose, not auto-detected - "which series were
        // affected" isn't something that can be told apart from "a
        // genuinely correct cover" after the fact. Add a series name here
        // if another one turns out to have the same problem.
        var affectedSeriesNames = new[] { "Wonder Woman" };

        var affectedCovers = db.Covers
            .Include(c => c.Issue)
            .Where(c => affectedSeriesNames.Contains(c.Issue.Series.Name)
                        && c.CoverImagePath != null && c.CoverImagePath != "")
            .ToList();

        if (affectedCovers.Count > 0)
        {
            foreach (var cover in affectedCovers)
                cover.CoverImagePath = null;
            db.SaveChanges();
            Console.WriteLine($"One-time cleanup: cleared {affectedCovers.Count} cover(s) saved with the wrong era's image ({string.Join(", ", affectedSeriesNames)}) - run Re-scan Existing Books to refill them correctly.");
        }

        settings.WrongEraCoverCleanupApplied = true;
        storeSettings.Save(settings);
    }
}

if (!app.Environment.IsDevelopment())
{
    app.UseExceptionHandler("/Error");
}

// MapStaticAssets() below fully replaces UseStaticFiles() in a Blazor
// Web App - having both registered at once is what just corrupted every
// static response (200/500 with an empty body): two middleware/endpoint
// layers both trying to write the same response.
app.UseAntiforgery();

// Cover art lives on disk as plain files (Cover.CoverImagePath), same as
// the desktop app reads them - this just streams that same file back as
// an http response so a plain <img src="..."> tag in a Razor page can
// show it.
//
// Fix (2026-11-24): this had NO caching headers at all - every single
// <img> tag re-downloaded the full image bytes from scratch on every
// page load, with no way for the browser to know it already had an
// up-to-date copy. Harmless when Dashboard only ever showed a handful of
// thumbnails, but Dashboard is now the ungated default landing page and
// its new Cool View alone renders up to ~24 cover images on every visit
// (see GetRecentCoverArt/GetUpcomingReleases) - this is what made
// navigating to Dashboard feel laggy. Passing `lastModified` here lets
// ASP.NET Core's built-in conditional-GET handling do the rest: the
// browser sends `If-Modified-Since` on a repeat request and gets a tiny
// 304 (no body) back instead of the full image again, with ZERO risk of
// ever serving a stale image after a real change - a cover's real file
// write time changes any time its CoverImagePath is replaced (a fresh
// Re-scan, a manual upload in Inventory, etc.), which invalidates this
// automatically. No query-string cache-busting needed here the way
// Inventory.razor's own <img> tags use one.
app.MapGet("/api/cover-image/{coverId:int}", async (int coverId, ComicDbContext db, HttpContext http) =>
{
    // Speed (2026-12-02): only the path is queried (not the whole Cover row),
    // the file is streamed from disk instead of read into memory first, and
    // the browser may reuse it for 5 minutes, then revalidates by date (a 304
    // with no body). Before, a grid of 50 covers re-downloaded all 50 every
    // render. Short on purpose: Repair can point a cover at a new file.
    var path = await db.Covers.Where(c => c.Id == coverId).Select(c => c.CoverImagePath).FirstOrDefaultAsync();
    if (string.IsNullOrWhiteSpace(path) || !File.Exists(path))
        return Results.NotFound();
    http.Response.Headers.CacheControl = "private, max-age=300";
    var contentType = path.EndsWith(".png", StringComparison.OrdinalIgnoreCase) ? "image/png" : "image/jpeg";
    return Results.File(path, contentType, lastModified: File.GetLastWriteTimeUtc(path), enableRangeProcessing: true);
});

// A figure's picture (Figures page), same caching as a cover's.
app.MapGet("/api/figure-image/{figureId:int}", (int figureId, FigureService figures, HttpContext http) =>
{
    var path = figures.ImagePathOf(figureId);
    if (string.IsNullOrWhiteSpace(path) || !File.Exists(path)) return Results.NotFound();
    http.Response.Headers.CacheControl = "private, max-age=300";
    var contentType = path.EndsWith(".png", StringComparison.OrdinalIgnoreCase) ? "image/png" : path.EndsWith(".webp", StringComparison.OrdinalIgnoreCase) ? "image/webp" : "image/jpeg";
    return Results.File(path, contentType, lastModified: File.GetLastWriteTimeUtc(path));
});

// One hi-res download per cover at a time: the popup prefetches it, then the zoom asks again.
var hiResFetches = new System.Collections.Concurrent.ConcurrentDictionary<int, Task<string?>>();
// GetHiResCoverPath blocks its thread for the whole download; Blazor needs those
// same pool threads to answer clicks (2026-12-11: 21 at once took 39 threads).
// Waiting here is async, so a queued download holds no thread.
var hiResSlots = new SemaphoreSlim(2);
app.MapGet("/api/cover-image/{coverId:int}/full", async (int coverId, ComicDbContext db, HttpContext http) =>
{
    // Never keep the zoom waiting on Lunar/PRH (2026-12-04: a spinner for 10 s, or for
    // good when their server hung). A hi-res copy not on disk yet downloads in the
    // background, in its own scope since this request may be gone by then; after
    // 30 s the thumbnail is sent instead, and the next zoom gets the big one.
    var fetch = hiResFetches.GetOrAdd(coverId, id => Task.Run(async () =>
    {
        await hiResSlots.WaitAsync();
        try
        {
            using var scope = app.Services.CreateScope();
            return scope.ServiceProvider.GetRequiredService<IAutoFetchService>().GetHiResCoverPath(id);
        }
        finally { hiResSlots.Release(); hiResFetches.TryRemove(id, out _); }
    }));
    // ?warm: the popup starting the download ahead of a zoom. Answered at once, so
    // a popup with many covers never ties up the browser's few connections.
    if (http.Request.Query.ContainsKey("warm")) return Results.NoContent();
    // 2026-12-05: was 2.5 s, about what one 5 MB Lunar original takes, so most first
    // zooms got the thumbnail. The zoom shows the thumbnail meanwhile now, so it can wait.
    var path = await Task.WhenAny(fetch, Task.Delay(30_000)) == fetch ? await fetch : null;
    var hiRes = path != null;
    path ??= (await db.Covers.FindAsync(coverId))?.CoverImagePath;
    if (string.IsNullOrWhiteSpace(path) || !File.Exists(path)) return Results.NotFound();
    var contentType = path.EndsWith(".png", StringComparison.OrdinalIgnoreCase) ? "image/png" : "image/jpeg";
    // A thumbnail standing in isn't cached, so the next zoom picks up the hi-res copy.
    http.Response.Headers.CacheControl = hiRes ? "private, max-age=3600" : "no-store";
    return Results.File(path, contentType, lastModified: File.GetLastWriteTimeUtc(path));
});

// Same idea as the cover-image endpoint above, but for
// StoreSettings.LogoPath - used on printed/on-screen receipts and
// (later) the Settings page's logo preview.
app.MapGet("/api/store-logo", async (IStoreSettingsService storeSettings) =>
{
    var path = storeSettings.Load().LogoPath;
    if (string.IsNullOrWhiteSpace(path) || !File.Exists(path))
        return Results.NotFound();

    var bytes = await File.ReadAllBytesAsync(path);
    var contentType = path.EndsWith(".png", StringComparison.OrdinalIgnoreCase) ? "image/png" : "image/jpeg";
    return Results.File(bytes, contentType);
});

// Browser-tab icon: the store logo, or the built-in one when no logo is set or
// its file is gone (a saved path from an old install folder showed a blank tab).
// The store's logo when one is set; otherwise the speech bubble at the size asked
// for (make-icons.py), so the taskbar gets a sharp one, not a stretched one. Sent
// from here, not redirected: Edge keeps a redirect's target for an hour, so the
// v= in App.razor's icon links would not reach a changed picture.
app.MapGet("/api/tab-icon", (IStoreSettingsService storeSettings, int? size) =>
{
    var path = storeSettings.Load().LogoPath;
    return !string.IsNullOrWhiteSpace(path) && File.Exists(path)
        ? Results.File(path, path.EndsWith(".png", StringComparison.OrdinalIgnoreCase) ? "image/png" : "image/jpeg")
        // A web path, not a disk path: found through wwwroot like any static file (also in a dev run, which has no wwwroot folder).
        : Results.File($"img/tab-icon-{(size is 48 or 256 ? size : 32)}.png", "image/png");
});

// A second double-click on Comic POS asks the copy already running to show its window (ShowRunningCopy).
app.MapPost("/api/show-window", () => { OpenApp(); return Results.NoContent(); });

// .NET 10's Static Web Assets are served as endpoints from the
// generated manifest (compression/fingerprinting included) - this is
// what serves framework files like _framework/blazor.web.js, plus
// everything under wwwroot (css/app.css, images, etc). Without this,
// blazor.web.js 404s and every @onclick/@oninput in the app silently
// does nothing (no circuit ever connects).
app.MapStaticAssets();

app.MapRazorComponents<App>()
    .AddInteractiveServerRenderMode();

// Build the shared catalog snapshots (CatalogCache) right after start-up, so
// the first visit to New Books / Series Browse / Dashboard doesn't wait.
app.Lifetime.ApplicationStarted.Register(() => Task.Run(() =>
{
    try
    {
        using var scope = app.Services.CreateScope();
        scope.ServiceProvider.GetRequiredService<IAutoFetchService>().GetNewBooksForList();
        scope.ServiceProvider.GetRequiredService<IInventoryService>().GetSeriesCards();
        scope.ServiceProvider.GetRequiredService<IDashboardService>().GetCatalogHealth();
    }
    catch (Exception ex) { Console.Error.WriteLine($"Cache warm-up skipped: {ex.Message}"); }
}));

app.Lifetime.ApplicationStarted.Register(() =>
{
    Console.WriteLine($"Comic POS is running at {storeUrl}");
    if (openBrowser) OpenApp();
    TrayIcon.Start(storeUrl, OpenApp, app.Lifetime);
});

app.Run();

// Our own window; the browser only when this PC can't show one.
void OpenApp()
{
    if (!AppWindow.Show(storeUrl, app.Lifetime)) OpenBrowser(storeUrl);
}

static async Task<bool> ShowRunningCopy(string url)
{
    try
    {
        AppWindow.LetOthersComeForward();
        using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(5) };
        return (await http.PostAsync(url + "api/show-window", null)).IsSuccessStatusCode;
    }
    catch (Exception) { return false; } // something else on this port, or an older version
}

static bool PortIsFree(int port)
{
    try
    {
        var probe = new System.Net.Sockets.TcpListener(System.Net.IPAddress.Loopback, port);
        probe.Start();
        probe.Stop();
        return true;
    }
    catch (System.Net.Sockets.SocketException) { return false; }
}

static void MoveOldAppFiles()
{
    var app = AppContext.BaseDirectory;
    var parked = Path.Combine(app, "old-app-files"); // last start's locked leftovers
    var old = Directory.GetFiles(app, "*.dll")
        .Concat(new[] { "createdump.exe", "ComicPos.Web.deps.json", "ComicPos.Web.runtimeconfig.json", "web.config" }.Select(f => Path.Combine(app, f)).Where(File.Exists))
        .Concat(Directory.Exists(parked) ? Directory.GetFiles(parked) : [])
        .ToList();
    if (old.Count == 0) return;
    var dest = Path.Combine(ComicPos.Core.ComicPosPaths.DataFolder, "Updates", $"old-app-files-{DateTime.Now:yyyy-MM-dd-HHmm}");
    Directory.CreateDirectory(dest);
    var moved = 0;
    foreach (var f in old)
    {
        try { File.Move(f, Path.Combine(dest, Path.GetFileName(f)), overwrite: true); moved++; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Already loaded (msquic.dll): Windows won't move it to another drive,
            // but renames it on the same one. Moved out on the next start.
            try { Directory.CreateDirectory(parked); File.Move(f, Path.Combine(parked, Path.GetFileName(f)), overwrite: true); } catch { }
        }
    }
    try { if (Directory.Exists(parked) && Directory.GetFileSystemEntries(parked).Length == 0) Directory.Delete(parked); } catch { }
    Console.WriteLine($"Moved {moved} file(s) from the older many-file version to {dest}.");
}

// "Comic POS" shortcuts (2026-12-05: "a shortcut like most things... search for it
// like a normal app"): in the app's own folder and the Start menu (what Windows
// search finds), refreshed every start so a moved folder still works; on the
// desktop only the first time, so one the store deleted stays deleted.
static void MakeShortcuts()
{
    var exe = Environment.ProcessPath;
    if (exe == null || !OperatingSystem.IsWindows()) return;
    var startMenu = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Programs), "Comic POS.lnk");
    var firstTime = !File.Exists(startMenu);
    try
    {
        dynamic shell = Activator.CreateInstance(Type.GetTypeFromProgID("WScript.Shell")!)!;
        void Make(string path)
        {
            var link = shell.CreateShortcut(path);
            link.TargetPath = exe;
            link.WorkingDirectory = Path.GetDirectoryName(exe);
            link.IconLocation = exe + ",0";
            link.Description = "Comic POS";
            link.Save();
        }
        Make(startMenu);
        Make(Path.Combine(AppContext.BaseDirectory, "Comic POS.lnk"));
        if (firstTime) Make(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory), "Comic POS.lnk"));
    }
    catch (Exception ex) { Console.WriteLine($"Shortcuts skipped: {ex.Message}"); }
}

static void OpenBrowser(string url)
{
    // Only when AppWindow can't be used. A window with no address bar or tabs (2026-12-05),
    // using Edge's app mode - Edge comes with Windows 10 and 11. Otherwise a normal tab.
    try { System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("msedge", $"--app={url}") { UseShellExecute = true }); return; }
    catch (Exception) { }
    try { System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(url) { UseShellExecute = true }); }
    catch (Exception ex) { Console.WriteLine($"Open {url} in a browser ({ex.Message})."); }
}
