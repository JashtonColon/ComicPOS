using ComicPos.Core.Models;
using ComicPos.Core.Services;
using Microsoft.EntityFrameworkCore;

namespace ComicPos.Data;

public class IssueHoldService : IIssueHoldService
{
    private readonly ComicDbContext _db;

    public IssueHoldService(ComicDbContext db)
    {
        _db = db;
    }

    private static string NormalizeCoverLetter(string? input)
    {
        var trimmed = (input ?? "").Trim().ToUpperInvariant();
        return trimmed.Length == 0 ? "A" : trimmed;
    }

    private static int NormalizeQuantity(int quantity) => quantity < 1 ? 1 : quantity;

    public IssueHold CreateHold(int customerId, int issueId, string coverLetter, int quantity = 1, string? notes = null)
    {
        var hold = new IssueHold
        {
            CustomerId = customerId,
            IssueId = issueId,
            CoverLetter = NormalizeCoverLetter(coverLetter),
            Quantity = NormalizeQuantity(quantity),
            Notes = notes,
            CreatedAt = DateTime.Now
        };

        _db.IssueHolds.Add(hold);
        _db.SaveChanges();
        return hold;
    }

    public List<IssueHold> GetOutstandingForIssue(int issueId)
    {
        return _db.IssueHolds
            .Include(h => h.Customer)
            .Where(h => h.IssueId == issueId && !h.IsFulfilled && !h.IsCancelled)
            .OrderBy(h => h.CreatedAt)
            .ToList();
    }

    public List<IssueHold> GetForCustomer(int customerId)
    {
        return _db.IssueHolds
            .Include(h => h.Issue).ThenInclude(i => i.Series)
            .Include(h => h.Issue).ThenInclude(i => i.Covers)
            .Where(h => h.CustomerId == customerId)
            .OrderByDescending(h => h.CreatedAt)
            .ToList();
    }

    public List<IssueHold> GetAllOutstanding()
    {
        return _db.IssueHolds
            .Include(h => h.Customer)
            .Include(h => h.Issue).ThenInclude(i => i.Series)
            .Include(h => h.Issue).ThenInclude(i => i.Covers)
            .Where(h => !h.IsFulfilled && !h.IsCancelled)
            .OrderBy(h => h.CreatedAt)
            .ToList();
    }

    // shortcut: a pull list has no "picked up" record and no start date, so a
    // subscriber's claim counts only on issues out in the last PullBoxDays
    // (their pull box) and ends once they've bought it. Upgrade if the store
    // keeps pull boxes much longer than this.
    public IssueHold CreateCustomHold(int customerId, string item, int quantity = 1, string? notes = null)
    {
        if (string.IsNullOrWhiteSpace(item)) throw new ArgumentException("Say what the hold is for.");
        var hold = new IssueHold
        {
            CustomerId = customerId, Item = item.Trim(), CoverLetter = "",
            Quantity = NormalizeQuantity(quantity), Notes = notes, CreatedAt = DateTime.Now
        };
        _db.IssueHolds.Add(hold);
        _db.SaveChanges();
        return hold;
    }

    private const int PullBoxDays = 30;

    public Dictionary<int, int> ShelfCopiesFor(IEnumerable<IssueHold> holds)
    {
        var result = new Dictionary<int, int>();
        var pullBoxStart = DateOnly.FromDateTime(DateTime.Today.AddDays(-PullBoxDays));
        foreach (var (issueId, letter) in holds.Where(h => h.IssueId != null).Select(h => (IssueId: h.IssueId!.Value, h.CoverLetter)).Distinct().ToList())
        {
            var issue = _db.Issues.Include(i => i.Covers).AsNoTracking().FirstOrDefault(i => i.Id == issueId);
            if (issue == null) continue;
            var coverIds = issue.Covers.Where(c => NormalizeCoverLetter(c.CoverLetter) == letter).Select(c => c.Id).ToList();
            var left = issue.Covers.Where(c => coverIds.Contains(c.Id)).Sum(c => c.StockQuantity);

            if (issue.ReleaseDate >= pullBoxStart)
            {
                // Net copies each customer has bought (returns are negative lines).
                var bought = _db.SaleLines
                    .Where(l => l.CoverId != null && coverIds.Contains(l.CoverId.Value) && !l.Sale.IsVoided && l.Sale.CustomerId != null)
                    .Select(l => new { CustomerId = l.Sale.CustomerId!.Value, l.Quantity })
                    .AsEnumerable()
                    .GroupBy(x => x.CustomerId)
                    .ToDictionary(g => g.Key, g => g.Sum(x => x.Quantity));
                var pulls = _db.PullListEntries
                    .Where(p => p.IsActive && p.SeriesId == issue.SeriesId && p.Customer.IsActive)
                    .AsNoTracking()
                    .AsEnumerable()
                    .Where(p => NormalizeCoverLetter(p.PreferredCoverLetter) == letter);
                left -= pulls.Sum(p => Math.Max(0, p.Quantity - bought.GetValueOrDefault(p.CustomerId)));
            }

            var queue = _db.IssueHolds
                .Where(h => h.IssueId == issueId && h.CoverLetter == letter && !h.IsFulfilled && !h.IsCancelled)
                .OrderBy(h => h.CreatedAt).ThenBy(h => h.Id)
                .Select(h => new { h.Id, h.Quantity })
                .ToList();
            foreach (var h in queue)
            {
                result[h.Id] = Math.Clamp(left, 0, h.Quantity);
                left -= h.Quantity;
            }
        }
        return result;
    }

    public void FulfillHold(int holdId)
    {
        var hold = _db.IssueHolds.FirstOrDefault(h => h.Id == holdId);
        if (hold == null) return;

        hold.IsFulfilled = true;
        hold.FulfilledAt = DateTime.Now;
        _db.SaveChanges();
    }

    // The Holds page search: a customer's name, a book the way staff say it
    // ("sonic 92", "Sonic the Hedgehog #92", "#92"), or words from the notes.
    // Book names match like Inventory's search (case, spaces, punctuation and
    // a leading "The" don't matter, via InventoryService's series key). Needs Customer and
    // Issue.Series loaded.
    public static bool MatchesSearch(IssueHold h, string? query)
    {
        var q = (query ?? "").Trim();
        if (q.Length == 0) return true;
        if (h.Customer.Name.Contains(q, StringComparison.OrdinalIgnoreCase)) return true;
        if (h.Notes?.Contains(q, StringComparison.OrdinalIgnoreCase) == true) return true;

        if (h.Issue == null) return h.Item?.Contains(q, StringComparison.OrdinalIgnoreCase) == true;
        var series = InventoryService.SearchKeyOf(h.Issue.Series.Name);
        bool SeriesHas(string text) => text.Trim().Length == 0 || series.Contains(InventoryService.TextKey(text), StringComparison.Ordinal);

        // Trailing number = issue number ("sonic 92"); but it may be part of
        // the title too ("x-men 97"), so the whole text as a name also counts.
        var m = System.Text.RegularExpressions.Regex.Match(q, @"^(.*?)\s*#?\s*(\d+(?:\.\d+)?)$");
        if (m.Success && float.TryParse(m.Groups[2].Value, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var number)
            && h.Issue.IssueNumber == number && SeriesHas(m.Groups[1].Value))
            return true;
        return SeriesHas(q);
    }

    public void SetOrdered(int holdId, bool ordered)
    {
        var hold = _db.IssueHolds.FirstOrDefault(h => h.Id == holdId);
        if (hold == null) return;

        hold.OrderedAt = ordered ? DateTime.Now : null;
        _db.SaveChanges();
    }

    public void RecordDeposit(int holdId, decimal amount)
    {
        var hold = _db.IssueHolds.Find(holdId) ?? throw new InvalidOperationException("That hold is gone.");
        hold.DepositAmount += amount;
        _db.SaveChanges();
    }

    public void SetNotes(int holdId, string? notes)
    {
        var hold = _db.IssueHolds.FirstOrDefault(h => h.Id == holdId);
        if (hold == null) return;

        hold.Notes = string.IsNullOrWhiteSpace(notes) ? null : notes.Trim();
        _db.SaveChanges();
    }

    public void CancelHold(int holdId)
    {
        var hold = _db.IssueHolds.FirstOrDefault(h => h.Id == holdId);
        if (hold == null) return;

        hold.IsCancelled = true;
        _db.SaveChanges();
    }
}
