using ComicPos.Core;
using ComicPos.Core.Models;
using ComicPos.Core.Services;
using Microsoft.EntityFrameworkCore;

namespace ComicPos.Data;

// The owner's and accountant's numbers (2026-12-12), shown on Books & Taxes.
// Every cost goes through CostMath, so this page, the profit report and the
// export always agree.
public class BookkeepingService
{
    private readonly ComicDbContext _db;
    private readonly IStoreSettingsService _settings;

    public BookkeepingService(ComicDbContext db, IStoreSettingsService settings)
    {
        _db = db;
        _settings = settings;
    }

    // --- Inventory value: what the stock on the shelf cost (count x cost) ---
    // The tax return wants this as of the last day of the year, and the app only
    // knows stock as it is now: run it at closing on Dec 31 (or before anything
    // sells on Jan 1) and keep the CSV.

    public record ValueItem(string Kind, string Group, string Title, string Barcode, int Copies, decimal UnitCost, bool Estimated, decimal Price)
    {
        public decimal TotalCost => SaleMath.Cents(UnitCost * Copies);
        public decimal TotalRetail => SaleMath.Cents(Price * Copies);
    }

    public record ValueRow(string Label, int Copies, decimal Cost, decimal Retail);

    public class InventoryValue
    {
        public DateTime At = DateTime.Now;
        public List<ValueItem> Items = new();
        public int Copies => Items.Sum(i => i.Copies);
        public decimal Cost => Items.Sum(i => i.TotalCost);
        public decimal Retail => Items.Sum(i => i.TotalRetail);
        public int EstimatedCopies => Items.Where(i => i.Estimated).Sum(i => i.Copies);
        public List<ValueRow> ByGroup => Items.GroupBy(i => i.Group, StringComparer.OrdinalIgnoreCase)
            .Select(g => new ValueRow(g.Key, g.Sum(i => i.Copies), g.Sum(i => i.TotalCost), g.Sum(i => i.TotalRetail)))
            .OrderByDescending(r => r.Cost).ToList();
    }

    // Oversold items (stock below 0) aren't on the shelf, so they count as none.
    public InventoryValue GetInventoryValue()
    {
        var s = _settings.Load();
        var r = new InventoryValue();
        foreach (var c in _db.Covers.AsNoTracking().Include(c => c.Issue).ThenInclude(i => i.Series).Where(c => c.StockQuantity > 0))
            r.Items.Add(new ValueItem("Comic", DistributorArchive.PublisherFolderName(c.Issue.Publisher),
                $"{TradeTitle.Plain(c.Issue.Series.Name)} #{c.Issue.IssueNumber:0.##} {CoverLabel.Of(c)}", c.Barcode,
                c.StockQuantity, CostMath.OfCover(c, s), c.Cost == null, c.Price));
        foreach (var f in _db.Figures.AsNoTracking().Where(f => f.StockQuantity > 0))
            r.Items.Add(new ValueItem("Figure", f.Brand ?? "Figures", f.Name, f.Barcode, f.StockQuantity, CostMath.OfFigure(f, s), f.Cost == null, f.Price));
        r.Items.Sort((a, b) => string.Compare(a.Title, b.Title, StringComparison.OrdinalIgnoreCase));
        return r;
    }

    public string InventoryValueCsv(InventoryValue v)
    {
        var inv = System.Globalization.CultureInfo.InvariantCulture;
        var sb = new System.Text.StringBuilder($"Inventory value at {v.At:yyyy-MM-dd HH:mm}\r\nKind,Publisher / brand,Title,Barcode,Copies,Unit cost,Cost estimated,Total cost,Price,Total retail\r\n");
        foreach (var i in v.Items)
            sb.Append(inv, $"{i.Kind},{Csv(i.Group)},{Csv(i.Title)},{Csv(i.Barcode)},{i.Copies},{i.UnitCost:0.00},{(i.Estimated ? "yes" : "no")},{i.TotalCost:0.00},{i.Price:0.00},{i.TotalRetail:0.00}\r\n");
        sb.Append(inv, $"Total,,,,{v.Copies},,,{v.Cost:0.00},,{v.Retail:0.00}\r\n");
        return sb.ToString();
    }

    // --- Write-offs: damaged, stolen, lost ---

    // Takes the copies out of stock at today's cost. Exactly one of coverId / figureId.
    public InventoryWriteOff WriteOff(int? coverId, int? figureId, int quantity, string reason, string? note, string? worker)
    {
        if (quantity < 1) throw new InvalidOperationException("Write off at least 1 copy.");
        if (!InventoryWriteOff.Reasons.Contains(reason)) throw new InvalidOperationException("Pick a reason.");
        var s = _settings.Load();
        var w = new InventoryWriteOff { Quantity = quantity, Reason = reason, Note = string.IsNullOrWhiteSpace(note) ? null : note.Trim(), Worker = worker };
        if (coverId is int cid)
        {
            var c = _db.Covers.Include(c => c.Issue).ThenInclude(i => i.Series).FirstOrDefault(c => c.Id == cid)
                ?? throw new InvalidOperationException("That cover is no longer on file.");
            c.StockQuantity -= quantity;   // may go below 0, like an oversell: the count was already off
            (w.CoverId, w.CostEach, w.Title) = (c.Id, CostMath.OfCover(c, s), $"{TradeTitle.Plain(c.Issue.Series.Name)} #{c.Issue.IssueNumber:0.##} {CoverLabel.Of(c)}");
        }
        else if (figureId is int fid)
        {
            var f = _db.Figures.Find(fid) ?? throw new InvalidOperationException("That figure is no longer on file.");
            f.StockQuantity -= quantity;
            (w.FigureId, w.CostEach, w.Title) = (f.Id, CostMath.OfFigure(f, s), f.Name);
        }
        else throw new InvalidOperationException("Nothing to write off.");
        _db.InventoryWriteOffs.Add(w);
        _db.SaveChanges();
        return w;
    }

    // from <= At < to, newest first.
    public List<InventoryWriteOff> GetWriteOffs(DateTime from, DateTime to) =>
        _db.InventoryWriteOffs.AsNoTracking().Where(w => w.At >= from && w.At < to).OrderByDescending(w => w.At).ToList();

    // --- Store credit owed: money customers can still spend (a liability) ---
    // Gift cards, deposits, return credit and loyalty rewards all land in the
    // credit ledger. Summed up to a date, it's what the store owed then; the
    // accountant lists it as a debt on the year-end balance sheet.

    public record CreditOwed(int CustomerId, string Name, decimal Balance);

    // Customers with a balance other than $0 at the start of `before` (null = now), biggest first.
    public List<CreditOwed> GetStoreCreditOwed(DateTime? before = null)
    {
        var q = _db.StoreCreditTransactions.AsNoTracking();
        if (before is DateTime b) q = q.Where(t => t.CreatedAt < b);
        // Summed here, not in SQL: SQLite can't add up decimals.
        var rows = q.Select(t => new { t.CustomerId, t.Customer.Name, t.Amount }).ToList();
        return rows.GroupBy(r => (r.CustomerId, r.Name))
            .Select(g => new CreditOwed(g.Key.CustomerId, g.Key.Name, g.Sum(r => r.Amount)))
            .Where(c => c.Balance != 0)
            .OrderByDescending(c => c.Balance).ToList();
    }

    // --- Accountant's export: one balanced journal entry per day ---
    // Columns QuickBooks Online's journal-entry import reads (Wave and others
    // map the same columns). A negative amount moves to the other side, so
    // every day's debits equal its credits; the accountant maps the account
    // names to their own chart of accounts once.

    public const string CashAccount = "Cash on hand", CardAccount = "Card payments (clearing)", NotRecordedAccount = "Undeposited funds",
        IncomeAccount = "Sales income", TaxAccount = "Sales tax payable", CogsAccount = "Cost of goods sold", InventoryAccount = "Inventory",
        ShrinkAccount = "Inventory shrinkage", CreditOwedAccount = "Store credit owed", CreditGivenAccount = "Store credit given (loyalty and adjustments)";

    public record JournalLine(DateOnly Day, string Account, decimal Debit, decimal Credit, string Memo);

    // Both days included. Voided sales are left out, like every report.
    public List<JournalLine> Journal(DateOnly from, DateOnly to)
    {
        var start = from.ToDateTime(TimeOnly.MinValue);
        var end = to.AddDays(1).ToDateTime(TimeOnly.MinValue);
        var s = _settings.Load();
        var sales = _db.Sales.AsNoTracking().Include(x => x.Lines).ThenInclude(l => l.Cover).Include(x => x.Lines).ThenInclude(l => l.Figure)
            .Where(x => x.SoldAt >= start && x.SoldAt < end && !x.IsVoided).ToList();
        var writeOffs = GetWriteOffs(start, end);
        var ledger = _db.StoreCreditTransactions.AsNoTracking().Where(t => t.CreatedAt >= start && t.CreatedAt < end)
            .Select(t => new { t.CreatedAt, t.Amount }).ToList();

        var lines = new List<JournalLine>();
        for (var d = from; d <= to; d = d.AddDays(1))
        {
            var day = sales.Where(x => DateOnly.FromDateTime(x.SoldAt) == d).ToList();
            decimal cash = 0, card = 0, notRecorded = 0, creditUsed = 0, revenue = 0, tax = 0, cost = 0;
            foreach (var sale in day)
            {
                var subtotal = sale.Lines.Sum(SaleMath.LineTotal);
                var due = subtotal + (sale.Tax ?? 0) - sale.StoreCreditUsed;
                revenue += subtotal;
                tax += sale.Tax ?? 0;
                creditUsed += sale.StoreCreditUsed;    // < 0: credit given (a return to credit, a gift card sold)
                cost += sale.Lines.Sum(l => CostMath.LineCost(l, s));
                if (sale.PaymentMethod == null) { notRecorded += due; continue; }
                cash += sale.CashAmount;
                // Not clamped at 0 like the Sales Reports card total: the entry must balance.
                card += due - sale.CashAmount;
            }
            var shrink = writeOffs.Where(w => DateOnly.FromDateTime(w.At) == d).Sum(w => SaleMath.Cents(w.CostEach * w.Quantity));
            // Credit that moved without a sale paying for it: loyalty rewards, credit given by hand.
            var otherCredit = ledger.Where(t => DateOnly.FromDateTime(t.CreatedAt) == d).Sum(t => t.Amount) + creditUsed;

            void Add(string account, decimal debit, string memo)
            {
                if (debit != 0) lines.Add(new JournalLine(d, account, Math.Max(0, debit), Math.Max(0, -debit), memo));
            }
            Add(CashAccount, cash, "Cash taken in, less cash refunds");
            Add(CardAccount, card, "Card payments, less card refunds");
            Add(NotRecordedAccount, notRecorded, "Sales from before payment type was saved");
            Add(CreditOwedAccount, creditUsed, creditUsed >= 0 ? "Store credit spent" : "Store credit given");
            Add(IncomeAccount, -revenue, "Sales after discounts, less returns");
            Add(TaxAccount, -tax, "Sales tax charged");
            Add(CogsAccount, cost, "Cost of items sold");
            Add(InventoryAccount, -cost, "Cost of items sold");
            Add(ShrinkAccount, shrink, "Written off: damaged, stolen, lost");
            Add(InventoryAccount, -shrink, "Written off: damaged, stolen, lost");
            Add(CreditGivenAccount, otherCredit, "Loyalty rewards and store credit by hand");
            Add(CreditOwedAccount, -otherCredit, "Loyalty rewards and store credit by hand");
        }
        return lines;
    }

    public string JournalCsv(DateOnly from, DateOnly to)
    {
        var inv = System.Globalization.CultureInfo.InvariantCulture;
        var sb = new System.Text.StringBuilder("Journal No,Journal Date,Account,Debits,Credits,Description\r\n");
        foreach (var l in Journal(from, to))
            sb.Append(inv, $"{l.Day:yyyyMMdd},{l.Day:MM/dd/yyyy},{Csv(l.Account)},{(l.Debit != 0 ? l.Debit.ToString("0.00", inv) : "")},{(l.Credit != 0 ? l.Credit.ToString("0.00", inv) : "")},{Csv(l.Memo)}\r\n");
        return sb.ToString();
    }

    // Quotes a field with a comma, quote or line break in it, as spreadsheets expect.
    // Titles come from distributor files and JBK: one starting with = + - @ would
    // run as a formula in Excel, so it gets a ' in front (shown as plain text).
    internal static string Csv(string? text)
    {
        text ??= "";
        if (text.Length > 0 && "=+-@\t\r".Contains(text[0])) text = "'" + text;
        return text.IndexOfAny(new[] { ',', '"', '\r', '\n' }) < 0 ? text : $"\"{text.Replace("\"", "\"\"")}\"";
    }
}
