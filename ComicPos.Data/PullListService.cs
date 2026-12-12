using ComicPos.Core.Models;
using ComicPos.Core.Services;
using Microsoft.EntityFrameworkCore;

namespace ComicPos.Data;

public class PullListService : IPullListService
{
    private readonly ComicDbContext _db;

    // shortcut: assumes the store got every pulled book (pulls are ordered);
    // upgrade if the store ever records what each shipment actually had.
    private const int PullBoxWindowDays = 90;

    public List<PullBox> GetPullBoxes()
    {
        var today = DateOnly.FromDateTime(DateTime.Today);
        var from = today.AddDays(-PullBoxWindowDays);
        var pulls = _db.PullListEntries.Include(p => p.Customer)
            .Where(p => p.IsActive && p.Customer.IsActive).ToList();
        var seriesIds = pulls.Select(p => p.SeriesId).ToHashSet();
        var issues = _db.Issues.Include(i => i.Series).Include(i => i.Covers)
            .Where(i => seriesIds.Contains(i.SeriesId) && i.ReleaseDate >= from && i.ReleaseDate <= today)
            .ToList().ToLookup(i => i.SeriesId);
        var customerIds = pulls.Select(p => p.CustomerId).ToHashSet();
        var bought = _db.SaleLines
            .Where(l => l.CoverId != null && !l.Sale.IsVoided && l.Sale.CustomerId != null && customerIds.Contains(l.Sale.CustomerId.Value))
            .GroupBy(l => new { Customer = l.Sale.CustomerId!.Value, l.Cover!.IssueId })
            .Select(g => new { g.Key.Customer, g.Key.IssueId, Qty = g.Sum(l => l.Quantity) })
            .ToList()
            .ToDictionary(x => (x.Customer, x.IssueId), x => x.Qty);
        var lastVisit = _db.Sales
            .Where(s => !s.IsVoided && s.CustomerId != null && customerIds.Contains(s.CustomerId.Value))
            .GroupBy(s => s.CustomerId!.Value)
            .Select(g => new { g.Key, Last = g.Max(s => s.SoldAt) })
            .ToDictionary(x => x.Key, x => x.Last);

        var boxes = new Dictionary<int, PullBox>();
        foreach (var p in pulls)
        foreach (var issue in issues[p.SeriesId])
        {
            var cover = issue.Covers.FirstOrDefault(c => c.CoverLetter == p.PreferredCoverLetter);
            if (cover == null) continue;
            var owed = p.Quantity - bought.GetValueOrDefault((p.CustomerId, issue.Id));
            if (owed <= 0) continue;
            if (!boxes.TryGetValue(p.CustomerId, out var box))
                boxes[p.CustomerId] = box = new PullBox { Customer = p.Customer, LastVisit = lastVisit.TryGetValue(p.CustomerId, out var lv) ? lv : null };
            box.Books.Add(new PullBoxBook { Cover = cover, Quantity = owed, Price = cover.Price, DaysWaiting = today.DayNumber - issue.ReleaseDate!.Value.DayNumber });
        }
        foreach (var b in boxes.Values) b.Books = b.Books.OrderByDescending(x => x.DaysWaiting).ToList();
        return boxes.Values.OrderByDescending(b => b.OldestDays).ThenBy(b => b.Customer.Name).ToList();
    }

    public PullListService(ComicDbContext db)
    {
        _db = db;
    }

    public List<PullListEntry> GetForCustomer(int customerId)
    {
        return _db.PullListEntries
            .Include(p => p.Series)
            .Where(p => p.CustomerId == customerId && p.IsActive)
            .OrderBy(p => p.Series.Name)
            .ToList();
    }

    public List<PullListEntry> GetForSeries(int seriesId)
    {
        return _db.PullListEntries
            .Include(p => p.Customer)
            .Where(p => p.SeriesId == seriesId && p.IsActive)
            .OrderBy(p => p.Customer.Name)
            .ToList();
    }

    // Normalizes whatever the UI sends into something that can't corrupt a
    // row: a blank/invalid cover always falls back to "A" rather than ever
    // being saved empty, and quantity can never go below 1 (a 0 or
    // negative "pull quantity" would silently drop the customer from the
    // FOC buy report with nothing to explain why).
    private static string NormalizeCoverLetter(string? input)
    {
        var trimmed = (input ?? "").Trim().ToUpperInvariant();
        return trimmed.Length == 0 ? "A" : trimmed;
    }

    private static int NormalizeQuantity(int quantity) => quantity < 1 ? 1 : quantity;

    // Idempotent: re-adding a series that was previously removed just
    // reactivates the existing row (and updates the cover/quantity/notes)
    // instead of creating a duplicate entry.
    public PullListEntry AddToPullList(int customerId, int seriesId, string preferredCoverLetter, int quantity = 1, string? notes = null)
    {
        var cover = NormalizeCoverLetter(preferredCoverLetter);
        var qty = NormalizeQuantity(quantity);

        var existing = _db.PullListEntries
            .FirstOrDefault(p => p.CustomerId == customerId && p.SeriesId == seriesId);

        if (existing != null)
        {
            existing.IsActive = true;
            existing.AutoDroppedAt = null;
            existing.PreferredCoverLetter = cover;
            existing.Quantity = qty;
            existing.Notes = notes;
            _db.SaveChanges();
            return existing;
        }

        var entry = new PullListEntry
        {
            CustomerId = customerId,
            SeriesId = seriesId,
            PreferredCoverLetter = cover,
            Quantity = qty,
            Notes = notes,
            IsActive = true
        };

        _db.PullListEntries.Add(entry);
        _db.SaveChanges();
        return entry;
    }

    public void UpdatePullListEntry(int entryId, string preferredCoverLetter, int quantity, string? notes)
    {
        var entry = _db.PullListEntries.FirstOrDefault(p => p.Id == entryId);
        if (entry == null) return;

        entry.PreferredCoverLetter = NormalizeCoverLetter(preferredCoverLetter);
        entry.Quantity = NormalizeQuantity(quantity);
        entry.Notes = notes;
        _db.SaveChanges();
    }

    // Soft delete, same pattern as Customer.IsActive, so history/audit isn't lost.
    public void RemoveFromPullList(int entryId)
    {
        var entry = _db.PullListEntries.FirstOrDefault(p => p.Id == entryId);
        if (entry != null)
        {
            entry.IsActive = false;
            entry.AutoDroppedAt = null; // removed by staff: never comes back by itself
            _db.SaveChanges();
        }
    }

    // A series is quiet when nothing is listed ahead and its last issue is
    // older than 6 months AND 3x its own longest break between issues. The
    // second part is for series that take long breaks: one that once went a
    // year between issues waits 3 years before its pulls drop. A first-ever
    // long break can still trip it, which is why a dropped pull comes back by
    // itself when the series lists a new issue (no customer has to ask again).
    public const int QuietMinDays = 183, QuietGapTimes = 3;

    public static bool IsQuiet(IReadOnlyList<DateOnly> releaseDates, DateOnly today)
    {
        if (releaseDates.Count == 0) return false; // never listed yet (e.g. a LOCG pull waiting for its first issue)
        var d = releaseDates.Distinct().OrderBy(x => x).ToList();
        if (d[^1] >= today) return false;
        var longestGap = d.Zip(d.Skip(1), (a, b) => b.DayNumber - a.DayNumber).DefaultIfEmpty(0).Max();
        return today.DayNumber - d[^1].DayNumber > Math.Max(QuietMinDays, QuietGapTimes * longestGap);
    }

    public List<string> AutoDropQuietSeries(DateTime now)
    {
        var today = DateOnly.FromDateTime(now);
        var entries = _db.PullListEntries.Include(p => p.Series).Include(p => p.Customer)
            .Where(p => p.IsActive || p.AutoDroppedAt != null).ToList();
        var ids = entries.Select(p => p.SeriesId).Distinct().ToList();
        var dates = _db.Issues
            .Where(i => ids.Contains(i.SeriesId) && i.Type == IssueType.SingleIssue && i.ReleaseDate != null)
            .Select(i => new { i.SeriesId, Date = i.ReleaseDate!.Value })
            .AsEnumerable().ToLookup(x => x.SeriesId, x => x.Date);

        var changes = new List<string>();
        foreach (var p in entries)
        {
            var mine = dates[p.SeriesId].ToList();
            var who = $"{p.Customer.Name}: {ComicPos.Core.TradeTitle.Plain(p.Series.Name)}";
            if (p.IsActive && !p.KeepThroughBreaks && IsQuiet(mine, today))
            {
                p.IsActive = false;
                p.AutoDroppedAt = now;
                changes.Add($"Dropped {who} (no new issue since {mine.Max():MMM yyyy})");
            }
            else if (!p.IsActive && p.AutoDroppedAt is { } dropped && mine.Count > 0 && mine.Max() > DateOnly.FromDateTime(dropped))
            {
                p.IsActive = true;
                p.AutoDroppedAt = null;
                changes.Add($"Back on {who} (new issue listed for {mine.Max():MMM d, yyyy})");
            }
        }
        if (changes.Count > 0) _db.SaveChanges();
        return changes;
    }

    public void KeepThroughBreaks(int entryId)
    {
        var p = _db.PullListEntries.Find(entryId);
        if (p == null) return;
        p.IsActive = true;
        p.AutoDroppedAt = null;
        p.KeepThroughBreaks = true;
        _db.SaveChanges();
    }

    public List<PullListEntry> GetAutoDropped(int customerId) =>
        _db.PullListEntries.Include(p => p.Series)
            .Where(p => p.CustomerId == customerId && !p.IsActive && p.AutoDroppedAt != null)
            .OrderBy(p => p.Series.Name).ToList();
}
