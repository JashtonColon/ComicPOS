using ComicPos.Core;
using ComicPos.Core.Models;
using ComicPos.Data;
using Xunit;

namespace ComicPos.Tests;

// 2026-12-12: what the store needs for its books and taxes - item cost,
// inventory value, profit, tax-exempt sales, write-offs, store credit owed
// and the accountant's export.
[Collection("DataDir")]
public class BooksAndTaxesTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "comicpos-test-" + Guid.NewGuid().ToString("N"));
    private readonly ComicDbContext _db;
    private readonly StoreSettings _store = new() { LunarDiscountPercent = 50, PrhDiscountPercent = 45, OtherDiscountPercent = 40 };

    public BooksAndTaxesTests()
    {
        Environment.SetEnvironmentVariable("COMICPOS_DATA_DIR", _dir);
        _db = new ComicDbContext();
        _db.Database.EnsureCreated();
        _db.Covers.AddRange(
            new Cover { Barcode = "LUN", CoverLetter = "A", Price = 4m, StockQuantity = 10, Distributor = "Lunar", Issue = new Issue { IssueNumber = 1, Publisher = "DC", Series = new Series { Name = "BATMAN" } } },
            new Cover { Barcode = "PRH", CoverLetter = "A", Price = 10m, StockQuantity = 3, Distributor = "PRH", Cost = 5.25m, Issue = new Issue { IssueNumber = 1, Publisher = "Marvel", Series = new Series { Name = "X-MEN" } } });
        _db.Figures.Add(new Figure { Name = "Groot", Barcode = "FIG", Price = 20m, StockQuantity = 2 });
        _db.Customers.Add(new Customer { Name = "Regular" });
        _db.SaveChanges();
    }

    public void Dispose()
    {
        _db.Dispose();
        Environment.SetEnvironmentVariable("COMICPOS_DATA_DIR", null);
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        try { Directory.Delete(_dir, true); } catch (IOException) { }
    }

    private CheckoutService Checkout() => new(_db, new InventoryService(_db), new CustomerService(_db));
    private Cover Cover(string barcode) => _db.Covers.Single(c => c.Barcode == barcode);

    private Sale Sell(params string[] barcodes)
    {
        var checkout = Checkout();
        var sale = checkout.StartSale();
        foreach (var b in barcodes) checkout.ScanItem(sale, b);
        sale.PaymentMethod = "Card";
        sale.Tax = 0;
        checkout.CompleteSale(sale);
        return sale;
    }

    // --- 1. Item cost ---

    [Fact]
    public void CostIsTypedInOrEstimatedFromTheDistributorDiscount()
    {
        Assert.Equal(2m, CostMath.OfCover(Cover("LUN"), _store));       // $4 Lunar at 50% off
        Assert.Equal(5.25m, CostMath.OfCover(Cover("PRH"), _store));    // typed in wins
        Assert.Equal(12m, CostMath.OfFigure(_db.Figures.Single(), _store)); // $20 at the "other" 40%
        Assert.Equal(1.5m, CostMath.OfLine(new SaleLine { Description = "Bag", PriceEach = 2.5m, Quantity = 1 }, _store));
    }

    [Fact]
    public void SaleKeepsTheCostItWasSoldAtAndAReturnCarriesIt()
    {
        var sale = Sell("PRH", "LUN");
        Assert.Equal(5.25m, sale.Lines.Single(l => l.Cover!.Barcode == "PRH").CostEach);
        Assert.Null(sale.Lines.Single(l => l.Cover!.Barcode == "LUN").CostEach);   // no cost typed in: estimated in reports

        Cover("PRH").Cost = 9m;   // a later price change doesn't rewrite the old sale
        _db.SaveChanges();
        Assert.Equal(5.25m, _db.SaleLines.Single(l => l.Cover!.Barcode == "PRH").CostEach);

        var line = sale.Lines.Single(l => l.Cover!.Barcode == "PRH");
        var refund = Checkout().ReturnItems(sale.Id, new Dictionary<int, int> { [line.Id] = 1 }, "Card", 0);
        Assert.Equal(5.25m, refund.Lines.Single().CostEach);
        Assert.Equal(-5.25m, CostMath.LineCost(refund.Lines.Single(), _store));
    }
}
