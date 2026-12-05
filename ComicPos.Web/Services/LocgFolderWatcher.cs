using ComicPos.Core.Services;
using ComicPos.Data;

namespace ComicPos.Web.Services;

// Once a minute: imports any LOCG Subscriptions export saved into the LOCG
// Import folder (see LocgPullImportService.ImportFromFolder). LOCG itself can't
// be fetched automatically - its data is behind the store's login and
// Cloudflare, and the POS never scrapes it - so the one manual step left is
// clicking Download on LOCG and saving the file there.
public class LocgFolderWatcher : BackgroundService
{
    private readonly IServiceProvider _services;
    private readonly ILogger<LocgFolderWatcher> _logger;

    public LocgFolderWatcher(IServiceProvider services, ILogger<LocgFolderWatcher> logger)
    {
        _services = services;
        _logger = logger;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromMinutes(1));
        do
        {
            try
            {
                using var scope = _services.CreateScope();
                var summary = scope.ServiceProvider.GetRequiredService<LocgPullImportService>()
                    .ImportFromFolder(scope.ServiceProvider.GetRequiredService<IStoreSettingsService>());
                if (summary != null) _logger.LogInformation("LOCG import: {Summary}", summary);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "LOCG folder import failed"); // try again next minute
            }
        } while (await timer.WaitForNextTickAsync(stoppingToken));
    }
}
