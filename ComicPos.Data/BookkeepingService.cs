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
