using ComicPos.Core.Services;
using Microsoft.EntityFrameworkCore;

namespace ComicPos.Data;

public class DashboardService : IDashboardService
{
    private readonly ComicDbContext _db;

    public DashboardService(ComicDbContext db)
    {
        _db = db;
    }

    public decimal GetRevenue(DateTime from, DateTime to)
    {
        var lines = _db.SaleLines
            .Include(l => l.Sale)
            .Where(l => l.Sale.SoldAt >= from && l.Sale.SoldAt <= to && !l.Sale.IsVoided)
            .ToList();

        return ComicPos.Core.SaleMath.Subtotal(lines);
    }

    public List<TopSellerEntry> GetTopSellingSeries(int days, int topN)
    {
        var since = DateTime.Now.AddDays(-days);

        return _db.SaleLines
            .Include(l => l.Sale)
            .Include(l => l.Cover).ThenInclude(c => c!.Issue).ThenInclude(i => i.Series)
            .Include(l => l.Figure)
            .Where(l => l.Sale.SoldAt >= since && !l.Sale.IsVoided)
            .ToList()
            .GroupBy(l => l.Cover?.Issue.Series.Name ?? l.Figure?.Name ?? l.Description ?? "")
            .Select(g => new TopSellerEntry { SeriesName = g.Key, QuantitySold = g.Sum(l => l.Quantity) })
            .OrderByDescending(e => e.QuantitySold)
            .Take(topN)
            .ToList();
    }

    private const int MaxLowStockRows = 50;

    public List<LowStockEntry> GetLowStock(int threshold)
    {
        // Every issue AutoFetchService discovers (up to ~10 months ahead
        // via the Extended Forecast/Comicade FOC sources) starts at
        // StockQuantity 0 the moment it's added - long before it ever
        // ships. Without the ReleaseDate filter below, those hundreds of
        // not-yet-released covers all satisfy "<= threshold" and flood
        // this list, burying the actual problem (something that sold out)
        // under books nobody could possibly have restocked yet.
        //
        // Second filter (2026-11-27): after the full-history Lunar/PRH
        // backfill, every one of ~27,000 catalog covers sat at stock 0, so
        // "<= threshold" matched ALL of them and the Dashboard rendered a
        // 27,000-row table (seconds of lag on every Stats View toggle). A
        // cover the shop never stocked isn't "running low" - so only count
        // covers that still have 1..threshold copies, or that sold down
        // to it (has at least one sale). Capped at MaxLowStockRows so a
        // flood can never freeze the page again.
        var today = DateOnly.FromDateTime(DateTime.Today);

        return _db.Covers
            .Where(c => c.StockQuantity <= threshold && c.Issue.ReleaseDate != null && c.Issue.ReleaseDate <= today)
            .Where(c => c.StockQuantity > 0 || _db.SaleLines.Any(l => l.CoverId == c.Id))
            .OrderBy(c => c.StockQuantity)
            .ThenBy(c => c.Issue.Series.Name)
            .Take(MaxLowStockRows)
            .Select(c => new LowStockEntry
            {
                SeriesName = c.Issue.Series.Name,
                StartYear = c.Issue.Series.StartYear,
                IssueNumber = c.Issue.IssueNumber,
                CoverLetter = c.CoverLetter,
                StockQuantity = c.StockQuantity
            })
            .ToList();
    }

    public List<RecentSaleEntry> GetRecentSales(int count)
    {
        return _db.Sales
            .Include(s => s.Customer)
            .Include(s => s.Lines)
            .Where(s => !s.IsVoided)
            .OrderByDescending(s => s.SoldAt)
            .Take(count)
            .ToList()
            .Select(s => new RecentSaleEntry
            {
                SaleId = s.Id,
                SoldAt = s.SoldAt,
                CustomerName = s.Customer?.Name,
                ItemCount = s.Lines.Sum(l => l.Quantity),
                Total = ComicPos.Core.SaleMath.Subtotal(s.Lines)
            })
            .ToList();
    }

    public List<CoverArtEntry> GetRecentCoverArt(int count)
    {
        return _db.Covers
            .Include(c => c.Issue).ThenInclude(i => i.Series)
            .Where(c => c.CoverImagePath != null && c.CoverImagePath != "")
            .OrderByDescending(c => c.Id)
            .Take(count)
            .ToList()
            .Select(c => new CoverArtEntry
            {
                CoverId = c.Id,
                SeriesName = c.Issue.Series.Name,
                IssueNumber = c.Issue.IssueNumber,
                CoverLetter = c.CoverLetter
            })
            .ToList();
    }

    public List<UpcomingReleaseEntry> GetUpcomingReleases(int count)
    {
        var today = DateOnly.FromDateTime(DateTime.Today);

        return _db.Covers
            .Include(c => c.Issue).ThenInclude(i => i.Series)
            .Where(c => c.CoverLetter == "A" && c.Issue.ReleaseDate != null && c.Issue.ReleaseDate >= today)
            .OrderBy(c => c.Issue.ReleaseDate)
            .Take(count)
            .ToList()
            .Select(c => new UpcomingReleaseEntry
            {
                CoverId = c.Id,
                SeriesName = c.Issue.Series.Name,
                IssueNumber = c.Issue.IssueNumber,
                ReleaseDate = c.Issue.ReleaseDate
            })
            .ToList();
    }

    public CatalogHealth GetCatalogHealth() => CatalogCache.Get("health", LoadCatalogHealth);

    private CatalogHealth LoadCatalogHealth()
    {
        var today = DateOnly.FromDateTime(DateTime.Today);
        ImportInfo? Latest(string dist) => _db.SourceFiles.AsNoTracking()
            .Where(f => f.Distributor == dist && f.ImportedAt != null)
            .OrderByDescending(f => f.ImportedAt)
            .Select(f => new ImportInfo { Period = f.Period, Kind = f.Kind, At = f.ImportedAt!.Value, Rows = f.RowCount, Error = f.ImportError })
            .FirstOrDefault();
        return new CatalogHealth
        {
            Series = _db.AllSeries.Count(),
            Issues = _db.Issues.Count(),
            Covers = _db.Covers.Count(),
            CoversWithoutImage = _db.Covers.Count(c => c.CoverImagePath == null || c.CoverImagePath == ""),
            IssuesWithoutCoverA = _db.Issues.Count(i => i.Covers.Any() && !i.Covers.Any(c => c.CoverLetter == "A")),
            IssuesWithoutCovers = _db.Issues.Count(i => !i.Covers.Any()),
            ReleasingNext30Days = _db.Issues.Count(i => i.Type == ComicPos.Core.Models.IssueType.SingleIssue && i.ReleaseDate >= today && i.ReleaseDate <= today.AddDays(30)),
            UnverifiedCovers = _db.Covers.Count(c => c.Distributor == null),
            LatestLunar = Latest(DistributorArchive.Lunar),
            LatestPrh = Latest(DistributorArchive.Prh),
        };
    }

    // A different random pick on every load (user, 2026-12-05): the first N by
    // date then name always showed the same A-Z slice. The cache holds the whole
    // window's list, so the shuffle happens after it, not inside it.
    public List<UpcomingReleaseEntry> GetReleases(DateOnly from, DateOnly to, int count, Func<string?, bool>? show = null) =>
        CatalogCache.Get($"releases {from} {to}", () => LoadReleases(from, to))
            .OrderBy(_ => Random.Shared.Next()).Where(e => show == null || show(e.ImagePath)).Take(count).ToList();

    private List<UpcomingReleaseEntry> LoadReleases(DateOnly from, DateOnly to)
    {
        // One projection query: the issue plus its best cover (A first, then
        // any with art) - no Include of every cover row.
        return _db.Issues.AsNoTracking()
            .Where(i => i.Type == ComicPos.Core.Models.IssueType.SingleIssue && i.ReleaseDate >= from && i.ReleaseDate <= to
                && i.Covers.Any(c => c.CoverImagePath != null && c.CoverImagePath != "") // the dashboard shows only books with a picture
                && !i.Series.Name.Contains("BUNDLE")) // Lunar's "BUNDLES OF 25" store packs aren't shelf books
            .Select(i => new
            {
                i.Id, i.SeriesId, SeriesName = i.Series.Name, i.IssueNumber, i.ReleaseDate, i.Publisher,
                CoverCount = i.Covers.Count(),
                Cover = i.Covers.OrderBy(c => c.CoverImagePath == null || c.CoverImagePath == "" ? 1 : 0)
                    .ThenBy(c => c.CoverLetter == "A" ? 0 : 1)
                    .Select(c => new { c.Id, c.CoverImagePath, HasImage = c.CoverImagePath != null && c.CoverImagePath != "" })
                    .First()
            })
            .ToList()
            .Select(x => new UpcomingReleaseEntry
            {
                CoverId = x.Cover.Id, HasImage = x.Cover.HasImage, ImagePath = x.Cover.CoverImagePath, IssueId = x.Id, SeriesId = x.SeriesId,
                SeriesName = x.SeriesName, IssueNumber = x.IssueNumber, ReleaseDate = x.ReleaseDate,
                Publisher = x.Publisher, CoverCount = x.CoverCount
            })
            .ToList();
    }
}
