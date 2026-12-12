using ComicPos.Core;
using ComicPos.Core.Models;
using ComicPos.Core.Services;
using Microsoft.EntityFrameworkCore;

namespace ComicPos.Data;

// Sales Reports and End of Day (2026-12-04) read from here, so both pages
// always show the same numbers for the same days. "Revenue" everywhere is
// what the books sold for after discounts, before tax - the same figure the
// Dashboard's Today/This Week/This Month cards show.
public class SalesReportService
{
    private readonly ComicDbContext _db;
    private readonly IStoreSettingsService? _settings;

    // No settings (older tests): costs are estimated at the default discounts.
    public SalesReportService(ComicDbContext db, IStoreSettingsService? settings = null)
    {
        _db = db;
        _settings = settings;
    }

    public enum Grouping { Day, Week, Month }

    // Cost = what the items sold cost the store (CostMath); Profit = Revenue - Cost.
    public record Row(string Label, int Sales, int Items, decimal Revenue, decimal Cost = 0)
    {
        public decimal Profit => Revenue - Cost;
    }

    public class Summary
    {
        public int Sales, Items, Singles, Trades, Figures, Other, Voided, Returns;
        public decimal Revenue, Tax, StoreCredit, Cash, Card, NotRecorded, VoidedRevenue, Refunded;
        public decimal Collected => Cash + Card + NotRecorded;  // money taken in, store credit excluded
        // Cost of goods sold (2026-12-12): returns take theirs back out.
        public decimal Cost;
        // Sold to tax-exempt customers (2026-12-12): the sales tax return asks for these on their own line.
        public decimal ExemptSales;
        public decimal Profit => Revenue - Cost;
        public decimal MarginPercent => Revenue == 0 ? 0 : Math.Round(Profit / Revenue * 100, 1);
        public List<Row> ByPeriod = new(), ByPublisher = new(), TopSeries = new();
    }

    private static decimal LineTotal(SaleLine l) => ComicPos.Core.SaleMath.LineTotal(l);

    // For the accountant (2026-12-11): one row per day, both days included.
    // Collected = cash + card + not recorded; store credit used isn't money in.
    public string DailyCsv(DateOnly from, DateOnly to)
    {
        var inv = System.Globalization.CultureInfo.InvariantCulture;
        var sb = new System.Text.StringBuilder("Date,Sales,Items,Revenue,Tax,Cash,Card,Not recorded,Collected,Store credit used,Refunded,Voided sales,Tax-exempt sales\r\n");
        for (var d = from; d <= to; d = d.AddDays(1))
        {
            var start = d.ToDateTime(TimeOnly.MinValue);
            var s = Summarize(start, start.AddDays(1));
            sb.Append(inv, $"{d:yyyy-MM-dd},{s.Sales},{s.Items},{s.Revenue:0.00},{s.Tax:0.00},{s.Cash:0.00},{s.Card:0.00},{s.NotRecorded:0.00},{s.Collected:0.00},{s.StoreCredit:0.00},{s.Refunded:0.00},{s.Voided},{s.ExemptSales:0.00}\r\n");
        }
        return sb.ToString();
    }

    // Monday, like the Dashboard's and New Books' weeks.
    public static DateTime WeekStart(DateTime d) => d.Date.AddDays(-(((int)d.DayOfWeek + 6) % 7));

    // Sales with from <= SoldAt < to.
    public Summary Summarize(DateTime from, DateTime to, Grouping grouping = Grouping.Day)
    {
        var sales = _db.Sales.AsNoTracking()
            .Include(s => s.Lines).ThenInclude(l => l.Cover).ThenInclude(c => c!.Issue).ThenInclude(i => i.Series)
            .Include(s => s.Lines).ThenInclude(l => l.Figure)
            .Where(s => s.SoldAt >= from && s.SoldAt < to)
            .ToList();
        var r = new Summary();
        foreach (var v in sales.Where(s => s.IsVoided)) { r.Voided++; r.VoidedRevenue += v.Lines.Sum(LineTotal); }

        var kept = sales.Where(s => !s.IsVoided).ToList();
        var lines = kept.SelectMany(s => s.Lines).ToList();
        // Returns are their own (negative) sales: they take their items and
        // money back out of the totals, but aren't counted as sales.
        // A sale with no lines is store credit bought (deposit, gift card): money in, nothing sold.
        r.Sales = kept.Count(s => s.RefundOfSaleId == null && s.Lines.Count > 0);
        r.Returns = kept.Count(s => s.RefundOfSaleId != null);
        // An exchange where the customer paid the difference gave nothing back.
        r.Refunded = -kept.Where(s => s.RefundOfSaleId != null).Sum(s => Math.Min(0, s.Lines.Sum(LineTotal) + (s.Tax ?? 0)));
        r.Items = lines.Sum(l => l.Quantity);
        r.Singles = lines.Where(l => l.Cover?.Issue.Type == IssueType.SingleIssue).Sum(l => l.Quantity);
        r.Figures = lines.Where(l => l.Figure != null).Sum(l => l.Quantity);
        r.Other = lines.Where(l => l.Cover == null && l.Figure == null).Sum(l => l.Quantity);
        r.Trades = r.Items - r.Singles - r.Figures - r.Other;
        r.Revenue = lines.Sum(LineTotal);
        r.ExemptSales = kept.Where(s => s.TaxExempt).Sum(s => s.Lines.Sum(LineTotal));
        var store = _settings?.Load() ?? new StoreSettings();
        decimal Cost(SaleLine l) => CostMath.LineCost(l, store);
        r.Cost = lines.Sum(Cost);
        foreach (var s in kept)
        {
            var due = s.Lines.Sum(LineTotal) + (s.Tax ?? 0) - s.StoreCreditUsed;
            r.Tax += s.Tax ?? 0;
            r.StoreCredit += Math.Max(0, s.StoreCreditUsed);   // credit given back on a return is not credit used
            if (s.PaymentMethod == null) { r.NotRecorded += due; continue; }
            r.Cash += s.CashAmount;
            // A card refund is money back out (negative); a sale never goes below 0.
            r.Card += s.RefundOfSaleId != null ? due - s.CashAmount : Math.Max(0, due - s.CashAmount);
        }

        r.ByPeriod = kept.GroupBy(s => grouping switch
                { Grouping.Month => new DateTime(s.SoldAt.Year, s.SoldAt.Month, 1), Grouping.Week => WeekStart(s.SoldAt), _ => s.SoldAt.Date })
            .OrderBy(g => g.Key)
            .Select(g => new Row(grouping switch
                {
                    Grouping.Month => g.Key.ToString("MMMM yyyy"),
                    Grouping.Week => $"Week of {g.Key:MMM d, yyyy}",
                    _ => g.Key.ToString("ddd MMM d, yyyy")
                }, g.Count(s => s.Lines.Count > 0), g.Sum(s => s.Lines.Sum(l => l.Quantity)), g.Sum(s => s.Lines.Sum(LineTotal)), g.Sum(s => s.Lines.Sum(Cost))))
            .ToList();
        // A figure counts under its brand and its own name.
        r.ByPublisher = Rows(lines, Cost, l => l.Cover != null ? DistributorArchive.PublisherFolderName(l.Cover.Issue.Publisher)
            : l.Figure != null ? l.Figure.Brand ?? "Figures" : "Other items");
        r.TopSeries = Rows(lines, Cost, l => l.Cover?.Issue.Series.Name ?? l.Figure?.Name ?? l.Description ?? "").Take(15).ToList();
        return r;
    }

    // Biggest revenue first. Sales counts the receipts a group appears on.
    private static List<Row> Rows(List<SaleLine> lines, Func<SaleLine, decimal> cost, Func<SaleLine, string> key) =>
        lines.GroupBy(key, StringComparer.OrdinalIgnoreCase)
            .Select(g => new Row(g.Key, g.Select(l => l.SaleId).Distinct().Count(), g.Sum(l => l.Quantity), g.Sum(LineTotal), g.Sum(cost)))
            .OrderByDescending(x => x.Revenue)
            .ToList();

    public record DrawerDay(DrawerCount? Open, DrawerCount? Close, decimal CashSales)
    {
        public decimal Expected => (Open?.Total ?? 0) + CashSales;
        public decimal? OverShort => Close == null ? null : Close.Total - Expected;
    }

    // The drawer is only counted at closing (2026-12-08): the opening is the
    // last closing count of an earlier day, since that cash stays in the drawer
    // overnight. Old opening counts (IsClose = false) are ignored. Cash = what
    // the day's sales left in the drawer (voided sales excluded: their cash went back).
    public DrawerDay GetDrawerDay(DateOnly day)
    {
        var from = day.ToDateTime(TimeOnly.MinValue);
        var to = from.AddDays(1);
        var closes = _db.DrawerCounts.AsNoTracking().Where(c => c.IsClose && c.CountedAt < to).OrderBy(c => c.CountedAt).ToList();
        var cash = _db.Sales.Where(s => s.SoldAt >= from && s.SoldAt < to && !s.IsVoided).Select(s => s.CashAmount).ToList().Sum();
        return new DrawerDay(closes.LastOrDefault(c => c.CountedAt < from), closes.LastOrDefault(c => c.CountedAt >= from), cash);
    }

    public void SaveDrawerCount(DrawerCount count)
    {
        _db.DrawerCounts.Add(count);
        _db.SaveChanges();
    }
}
