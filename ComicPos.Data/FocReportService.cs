using ComicPos.Core.Services;
using Microsoft.EntityFrameworkCore;

namespace ComicPos.Data;

public class FocReportService : IFocReportService
{
    private readonly ComicDbContext _db;

    // Shelf estimate looks at this many of a series' latest issues that have been
    // out at least a week (time to sell) and at most four months.
    private const int ShelfIssues = 3;

    public FocReportService(ComicDbContext db)
    {
        _db = db;
    }

    public List<FocReportEntry> GetUpcomingFocReport(int daysAhead)
    {
        var today = DateOnly.FromDateTime(DateTime.Now);
        var through = today.AddDays(daysAhead);

        var issues = _db.Issues
            .Include(i => i.Series)
            .Include(i => i.Covers)
            .Where(i => i.FocDate != null && i.FocDate >= today && i.FocDate <= through)
            .ToList();

        // Speed (2026-12-02): every active subscription in ONE query, grouped
        // by series - this used to query the pull lists once per issue in the
        // window (hundreds of round trips for a month of FOCs).
        var seriesIds = issues.Select(i => i.SeriesId).ToHashSet();
        var pullsBySeries = _db.PullListEntries
            .Include(p => p.Customer)
            .Where(p => p.IsActive && seriesIds.Contains(p.SeriesId))
            .ToList()
            .ToLookup(p => p.SeriesId);

        var issueIds = issues.Select(i => i.Id).ToHashSet();
        var holdsByIssue = _db.IssueHolds
            .Where(h => !h.IsFulfilled && !h.IsCancelled && h.IssueId != null && issueIds.Contains(h.IssueId.Value))
            .ToList()
            .ToLookup(h => h.IssueId!.Value);

        var shelf = ShelfSalesPerIssue(seriesIds, today);

        var result = new List<FocReportEntry>();

        foreach (var issue in issues)
        {
            var availableCovers = issue.Covers
                .Select(c => c.CoverLetter.Trim().ToUpperInvariant())
                .Distinct()
                .OrderBy(c => c)
                .ToList();

            var subscribers = pullsBySeries[issue.SeriesId]
                .Select(p => new FocReportSubscriber
                {
                    CustomerName = p.Customer.Name,
                    PreferredCover = p.PreferredCoverLetter,
                    Quantity = p.Quantity,
                    // No covers on file at all (not received/entered yet)
                    // isn't a real mismatch - nothing to compare against -
                    // so only flag it once this issue actually has covers.
                    CoverIsAvailable = availableCovers.Count == 0
                        || availableCovers.Contains(p.PreferredCoverLetter.Trim().ToUpperInvariant())
                })
                .ToList();

            var order = new Dictionary<string, CoverOrderLine>();
            CoverOrderLine Line(string letter)
            {
                var key = letter.Trim().ToUpperInvariant();
                return order.TryGetValue(key, out var l) ? l : order[key] = new CoverOrderLine { CoverLetter = key };
            }
            foreach (var s in subscribers) Line(s.PreferredCover).Pulls += s.Quantity;
            foreach (var h in holdsByIssue[issue.Id]) Line(h.CoverLetter).Holds += h.Quantity;
            // Shelf copies go on the main cover only: variants are pull/hold orders.
            if (shelf.TryGetValue(issue.SeriesId, out var shelfCopies) && shelfCopies > 0) Line("A").Shelf = shelfCopies;

            if (order.Count == 0) continue; // no one wants it and it doesn't sell - not a buy decision

            result.Add(new FocReportEntry
            {
                SeriesName = issue.Series.Name,
                StartYear = issue.Series.StartYear,
                IssueNumber = issue.IssueNumber,
                FocDate = issue.FocDate,
                Subscribers = subscribers,
                AvailableCoverLetters = availableCovers,
                Order = order.Values.OrderBy(o => o.CoverLetter).ToList()
            });
        }

        return result
            .OrderBy(e => e.FocDate)
            .ThenBy(e => e.SeriesName)
            .ThenBy(e => e.IssueNumber)
            .ToList();
    }

    // Copies per issue a series sells to people who don't pull it, averaged
    // over its latest few issues and rounded. Returns are netted out (their
    // lines have negative quantities); voided sales don't count.
    // shortcut: an average of the last 3 issues, no trend or season; upgrade if
    // orders swing too much (e.g. weight recent issues, or a per-series override).
    private Dictionary<int, int> ShelfSalesPerIssue(IReadOnlyCollection<int> seriesIds, DateOnly today)
    {
        var from = today.AddDays(-120);
        var until = today.AddDays(-7);
        var recent = _db.Issues
            .Where(i => seriesIds.Contains(i.SeriesId) && i.ReleaseDate >= from && i.ReleaseDate <= until)
            .Select(i => new { i.Id, i.SeriesId, i.ReleaseDate })
            .ToList()
            .GroupBy(i => i.SeriesId)
            .ToDictionary(g => g.Key, g => g.OrderByDescending(i => i.ReleaseDate).Take(ShelfIssues).Select(i => i.Id).ToList());
        if (recent.Count == 0) return new();

        var issueIds = recent.Values.SelectMany(x => x).ToHashSet();
        var sold = _db.SaleLines
            .Where(l => l.CoverId != null && !l.Sale.IsVoided && issueIds.Contains(l.Cover!.IssueId))
            .Select(l => new { l.Cover!.IssueId, l.Sale.CustomerId, l.Quantity })
            .ToList();
        var pullers = _db.PullListEntries
            .Where(p => seriesIds.Contains(p.SeriesId))
            .Select(p => new { p.SeriesId, p.CustomerId })
            .ToList()
            .Select(p => (p.SeriesId, p.CustomerId))
            .ToHashSet();
        var seriesOf = recent.SelectMany(kv => kv.Value.Select(id => (id, kv.Key))).ToDictionary(x => x.id, x => x.Key);

        var result = new Dictionary<int, int>();
        foreach (var (seriesId, ids) in recent)
        {
            var offShelf = sold
                .Where(s => seriesOf[s.IssueId] == seriesId && !(s.CustomerId is int c && pullers.Contains((seriesId, c))))
                .Sum(s => s.Quantity);
            result[seriesId] = (int)Math.Round(Math.Max(0, offShelf) / (double)ids.Count, MidpointRounding.AwayFromZero);
        }
        return result;
    }

    public List<ShelfLeftover> GetShelfLeftovers()
    {
        var today = DateOnly.FromDateTime(DateTime.Now);
        var from = today.AddDays(-120);
        var until = today.AddDays(-30);
        var issues = _db.Issues
            .Include(i => i.Series)
            .Include(i => i.Covers)
            .Where(i => i.ReleaseDate >= from && i.ReleaseDate <= until && i.Covers.Any(c => c.StockQuantity > 0))
            .ToList();
        if (issues.Count == 0) return new();

        var ids = issues.Select(i => i.Id).ToHashSet();
        var held = _db.IssueHolds
            .Where(h => !h.IsFulfilled && !h.IsCancelled && h.IssueId != null && ids.Contains(h.IssueId.Value))
            .GroupBy(h => h.IssueId!.Value)
            .Select(g => new { g.Key, Qty = g.Sum(h => h.Quantity) })
            .ToDictionary(x => x.Key, x => x.Qty);
        var sold = _db.SaleLines
            .Where(l => l.CoverId != null && !l.Sale.IsVoided && ids.Contains(l.Cover!.IssueId))
            .GroupBy(l => l.Cover!.IssueId)
            .Select(g => new { g.Key, Qty = g.Sum(l => l.Quantity) })
            .ToDictionary(x => x.Key, x => x.Qty);

        return issues
            .GroupBy(i => i.Series)
            .Select(g => new ShelfLeftover
            {
                SeriesName = g.Key.Name,
                StartYear = g.Key.StartYear,
                IssuesLooked = g.Count(),
                SoldOffShelf = g.Sum(i => sold.GetValueOrDefault(i.Id)),
                LeftOver = g.Sum(i => Math.Max(0, i.Covers.Sum(c => c.StockQuantity) - held.GetValueOrDefault(i.Id)))
            })
            .Where(x => x.LeftOver > 0)
            .OrderByDescending(x => x.LeftOver)
            .ThenBy(x => x.SeriesName)
            .ToList();
    }
}
