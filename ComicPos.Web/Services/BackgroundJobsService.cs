using ComicPos.Core.Services;

namespace ComicPos.Web.Services;

// Web equivalent of MainForm's hourly maintenance timer: the weekly New
// Books check, the daily FOC-report auto-email, and the daily auto-backup.
//
// Runs on its own background timer with its own DI scope (and therefore
// its own DbContext instance) per tick - deliberately NOT reusing a
// browser circuit's scoped services the way a page does. A Blazor Server
// circuit's scope lives for as long as that browser tab stays connected,
// so if this ran inside a page's scope instead, a slow Comic Vine check
// kicked off from one open tab would hold that same tab's DbContext while
// the person tried to click around elsewhere in it - EF Core's DbContext
// isn't safe for concurrent use the same instance, which is exactly the
// freeze the desktop app's Task.Run/form-disable wrapper existed to avoid.
// A dedicated scope per tick sidesteps that entirely instead of trying to
// replicate the desktop's "disable the whole form" approach for a web app
// where "the whole form" would have to mean every open tab at once.
public class BackgroundJobsService : BackgroundService
{
    private readonly IServiceProvider _services;
    private readonly ILogger<BackgroundJobsService> _logger;

    public BackgroundJobsService(IServiceProvider services, ILogger<BackgroundJobsService> logger)
    {
        _services = services;
        _logger = logger;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        // Also try once at startup, in case the app is only ever kept
        // running briefly and the hourly tick would rarely get a chance
        // to fire - same reasoning as MainForm's own startup call.
        await RunOnceAsync();

        using var timer = new PeriodicTimer(TimeSpan.FromHours(1));
        while (!stoppingToken.IsCancellationRequested && await timer.WaitForNextTickAsync(stoppingToken))
        {
            await RunOnceAsync();
        }
    }

    private async Task RunOnceAsync()
    {
        try
        {
            using var scope = _services.CreateScope();
            var autoFetch = scope.ServiceProvider.GetRequiredService<IAutoFetchService>();
            var email = scope.ServiceProvider.GetRequiredService<IEmailService>();
            var emailSettings = scope.ServiceProvider.GetRequiredService<IEmailSettingsService>();
            var focReport = scope.ServiceProvider.GetRequiredService<IFocReportService>();
            var backupService = scope.ServiceProvider.GetRequiredService<IBackupService>();
            var storeSettings = scope.ServiceProvider.GetRequiredService<IStoreSettingsService>();

            // CheckForNewIssues can mean dozens of sequential Comic Vine
            // HTTP calls - fine to block this background tick's own thread
            // for a while, since nothing else is waiting on it the way the
            // desktop app's UI thread was.
            // Own threads, not the shared pool the pages run on: these can block
            // on downloads for minutes (the first fill: hours).
            await Task.Factory.StartNew(() => RunFirstCatalogFillIfNeeded(autoFetch, storeSettings, scope.ServiceProvider.GetRequiredService<ComicPos.Data.ComicDbContext>()), TaskCreationOptions.LongRunning);
            await Task.Factory.StartNew(() => RunWeeklyCheckIfDue(autoFetch), TaskCreationOptions.LongRunning);
            if (!storeSettings.Load().PrhFormatsBackfilled)
            {
                await Task.Factory.StartNew(() => autoFetch.BackfillPrhFormats(), TaskCreationOptions.LongRunning);
                var s = storeSettings.Load();
                s.PrhFormatsBackfilled = true;
                storeSettings.Save(s);
            }
            // Not while Check everything runs: it is filing covers into these folders.
            if (!(storeSettings.Load() is { CoverFoldersByPublisher: true, CoverFolderNamesFixed: true }) && !FullCheckService.Running)
            {
                var moved = await Task.Factory.StartNew(() => autoFetch.FileSeriesFoldersByPublisher(CancellationToken.None), TaskCreationOptions.LongRunning);
                _logger.LogInformation("Cover folders: {Moved} series folder(s) moved into publisher folders", moved);
                var s = storeSettings.Load();
                s.CoverFoldersByPublisher = s.CoverFolderNamesFixed = true;
                storeSettings.Save(s);
            }
            // LOCG subscriptions to series that weren't solicited yet: added once an import brought them in.
            scope.ServiceProvider.GetRequiredService<ComicPos.Data.LocgPullImportService>().ResolveWaiting();
            TrySendAutoFocReport(email, emailSettings, focReport);
            TryAutoBackup(backupService, storeSettings);
        }
        catch (Exception ex)
        {
            // Never let one bad tick (DB momentarily locked, disk full,
            // Comic Vine unreachable, etc.) take down the whole background
            // loop - log it and just try again next hour.
            _logger.LogError(ex, "Comic POS background maintenance tick failed");
        }
    }

    // A new install starts with an empty catalog (2026-12-03: "no more buttons
    // to download"). The first start fetches everything Lunar and PRH offer -
    // the same as Repair Catalog's "Fetch Everything", pictures included -
    // by itself, from the distributors' own servers, then GCD's back issues,
    // then JBK International's figures.
    // A store that already has its catalog (more than a few months of
    // distributor files) just marks it done. Quitting halfway is fine: the
    // next start carries on, and files already downloaded are reused.
    public static string? FirstFillStatus { get; private set; }

    private void RunFirstCatalogFillIfNeeded(IAutoFetchService autoFetch, IStoreSettingsService storeSettings, ComicPos.Data.ComicDbContext db)
    {
        var settings = storeSettings.Load();
        if (settings.FirstCatalogFillDone || FullCheckService.Running) return;
        // Not before the store is set up and has said whether it has a catalog flash drive
        // (the Dashboard asks; CatalogDriveService) - loading one fills the catalog instead.
        var workers = new ComicPos.Data.WorkerService(db);
        while (workers.NeedsFirstRunSetup() || ComicPos.Data.CatalogDriveService.ChoicePending(db, storeSettings.Load()))
            Thread.Sleep(TimeSpan.FromSeconds(30));
        settings = storeSettings.Load(); // the answer may have changed it
        if (settings.FirstCatalogFillDone) return;
        if (db.SourceFiles.Count() >= 50)
        {
            settings.FirstCatalogFillDone = true;
            storeSettings.Save(settings);
            return;
        }
        FirstFillStatus = "Starting...";
        try
        {
            autoFetch.FetchAllHistoryBothDistributors(line => FirstFillStatus = line);
            // Then GCD's back issues since 2020 (its small index comes from this
            // repo's "gcd-data" release - see GcdDump). Offline: Repair Catalog's
            // GCD import can be run later.
            autoFetch.ImportFromGcd(dryRun: false, line => FirstFillStatus = "GCD back issues: " + line);
            // Then JBK's figures. On its own: JBK being unreachable mustn't make the
            // next start redo the whole comic fill - Check everything picks figures up later.
            try { new ComicPos.Data.FigureService(db).UpdateFromJbk(line => FirstFillStatus = "Figures: " + line); }
            catch (Exception ex) { _logger.LogWarning(ex, "First-start JBK figures skipped"); }
            settings = storeSettings.Load();
            settings.FirstCatalogFillDone = true;
            storeSettings.Save(settings);
            _logger.LogInformation("First-start catalog fill finished.");
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "First-start catalog fill stopped - it carries on at the next start");
        }
        finally
        {
            FirstFillStatus = null;
        }
    }

    private void RunWeeklyCheckIfDue(IAutoFetchService autoFetch)
    {
        // Never beside 'Check everything' - it syncs as its own first step.
        if (FullCheckService.Running || !autoFetch.IsWeeklyCheckDue()) return;
        try
        {
            autoFetch.CheckForNewIssues();
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Weekly New Books check failed");
        }
    }

    // Opt-in (Settings > Email > "Auto-email FOC report daily"). Sends the
    // same compact buy report the FOC Report page's "Send Email to Admin"
    // button sends, once a day, with no manual click needed. Skipped
    // entirely if there's nothing to buy, to avoid pointless daily noise;
    // skipped (and retried next hour) if sending fails, e.g. bad SMTP
    // settings or no network, so one bad night doesn't disable it for good.
    private void TrySendAutoFocReport(IEmailService email, IEmailSettingsService emailSettings, IFocReportService focReport)
    {
        var settings = emailSettings.Load();
        if (!settings.AutoSendFocReport) return;
        if (settings.LastFocReportSentAt.HasValue &&
            (DateTime.Now - settings.LastFocReportSentAt.Value).TotalHours < 20)
            return;

        try
        {
            var daysAhead = settings.FocReportDaysAhead > 0 ? settings.FocReportDaysAhead : 14;
            var entries = focReport.GetUpcomingFocReport(daysAhead);
            if (entries.Count > 0)
                email.SendFocReport(entries, settings);

            settings.LastFocReportSentAt = DateTime.Now;
            emailSettings.Save(settings);
        }
        catch (Exception ex)
        {
            // Leave LastFocReportSentAt untouched so the next tick retries.
            _logger.LogWarning(ex, "Auto FOC report email failed");
        }
    }

    // Opt-out (Settings > Backups > "Automatically back up daily"). Mirrors
    // TrySendAutoFocReport's "is it time yet?" shape exactly, just against
    // BackupService/LastAutoBackupAt instead of the email side.
    private void TryAutoBackup(IBackupService backupService, IStoreSettingsService storeSettings)
    {
        var settings = storeSettings.Load();
        if (!settings.AutoBackupEnabled) return;
        if (settings.LastAutoBackupAt.HasValue &&
            (DateTime.Now - settings.LastAutoBackupAt.Value).TotalHours < 20)
            return;

        try
        {
            backupService.BackupNow();
            if (backupService.CopyProblem != null) _logger.LogWarning("Auto backup: {Problem}", backupService.CopyProblem);
            settings.LastAutoBackupAt = DateTime.Now;
            storeSettings.Save(settings);
        }
        catch (Exception ex)
        {
            // Leave LastAutoBackupAt untouched so the next tick retries -
            // e.g. the disk was briefly full or the backups folder was
            // locked by another process.
            _logger.LogWarning(ex, "Auto backup failed");
        }
    }
}
