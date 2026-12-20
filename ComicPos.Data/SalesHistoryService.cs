using ComicPos.Core.Models;
using ComicPos.Core.Services;
using Microsoft.EntityFrameworkCore;

namespace ComicPos.Data;

public class SalesHistoryService : ISalesHistoryService
{
    private readonly ComicDbContext _db;

    public SalesHistoryService(ComicDbContext db)
    {
        _db = db;
    }

    public List<SaleLine> GetHistoryForSeries(string seriesNameSearch)
    {
        return _db.SaleLines
            .Include(l => l.Cover).ThenInclude(c => c.Issue).ThenInclude(i => i.Series)
            .Include(l => l.Sale)
            .Where(l => EF.Functions.Like(l.Cover.Issue.Series.Name, $"%{seriesNameSearch}%"))
            .OrderByDescending(l => l.Sale.SoldAt)
            .ToList();
    }

    public List<string> GetSeriesWithSales()
    {
        return _db.SaleLines
            .Where(l => l.CoverId != null) // comics only
            .Select(l => l.Cover!.Issue.Series.Name)
            .Distinct()
            .ToList();
    }

    public List<Issue> GetIssuesWithSales(string seriesName)
    {
        return _db.SaleLines
            .Where(l => l.Cover.Issue.Series.Name == seriesName)
            .Select(l => l.Cover.Issue)
            .Distinct()
            .ToList();
    }

    public List<SaleLine> GetSalesForIssue(int issueId)
    {
        return _db.SaleLines
            .Include(l => l.Cover).ThenInclude(c => c.Issue).ThenInclude(i => i.Series)
            .Include(l => l.Sale)
            .Where(l => l.Cover.IssueId == issueId)
            .OrderByDescending(l => l.Sale.SoldAt)
            .ToList();
    }

    // What the customer kept: a returned copy comes off the line it was bought
    // on, and the return's own (negative) lines aren't listed. Untracked, so
    // lowering Quantity here can never be saved back to the sale.
    public List<SaleLine> GetHistoryForCustomer(int customerId)
    {
        var lines = _db.SaleLines.AsNoTracking()
            .Include(l => l.Cover).ThenInclude(c => c!.Issue).ThenInclude(i => i.Series)
            .Include(l => l.Figure)
            .Include(l => l.Sale)
            .Where(l => l.Sale.CustomerId == customerId)
            .OrderByDescending(l => l.Sale.SoldAt)
            .ToList();
        var returned = lines.Where(l => l.ReturnedFromLineId != null && !l.Sale.IsVoided)
            .GroupBy(l => l.ReturnedFromLineId!.Value).ToDictionary(g => g.Key, g => -g.Sum(l => l.Quantity));
        foreach (var l in lines) l.Quantity -= returned.GetValueOrDefault(l.Id);
        return lines.Where(l => l.Quantity > 0).ToList();
    }

    // One day's receipts, newest first, voided ones and returns included
    // (the Receipts page, 2026-12-06). Read fresh, untracked: this page's
    // DbContext lives as long as the browser tab, and a tracked copy would
    // keep showing a sale as it was before a void or a return.
    public List<Sale> GetSalesOn(DateOnly day)
    {
        var from = day.ToDateTime(TimeOnly.MinValue);
        var to = from.AddDays(1);
        return WholeSales().Where(s => s.SoldAt >= from && s.SoldAt < to).OrderByDescending(s => s.SoldAt).ToList();
    }

    // Every receipt of one customer, newest first (2026-12-20): whole sales, not
    // the item-by-item purchase history above.
    public List<Sale> GetSalesForCustomer(int customerId) =>
        WholeSales().Where(s => s.CustomerId == customerId).OrderByDescending(s => s.SoldAt).ToList();

    // A sale with everything its receipt shows.
    private IQueryable<Sale> WholeSales() => _db.Sales.AsNoTracking()
        .Include(s => s.Customer)
        .Include(s => s.Lines).ThenInclude(l => l.Cover).ThenInclude(c => c!.Issue).ThenInclude(i => i.Series)
        .Include(s => s.Lines).ThenInclude(l => l.Figure);
}
