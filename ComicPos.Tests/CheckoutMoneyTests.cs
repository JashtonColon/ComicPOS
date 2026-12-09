using ComicPos.Core;
using ComicPos.Core.Models;
using ComicPos.Data;
using Xunit;

namespace ComicPos.Tests;

// The register's money (2026-12-06): totals to the cent, stock out and back
// on a void, store credit spent and refunded, and a backup that restores.
public class SaleMathTests
{
    private static SaleLine Line(decimal price, int qty = 1, decimal discount = 0) =>
        new() { PriceEach = price, Quantity = qty, DiscountPercent = discount };

    [Fact]
    public void TaxIsRoundedToTheCentSoTheShownTotalIsWhatsCharged()
    {
        // 3.99 x 6.875% = 0.27431: the register used to want $4.26431 and refuse $4.26 in cash.
        var subtotal = SaleMath.Subtotal(new[] { Line(3.99m) });
        Assert.Equal(0.27m, SaleMath.Tax(subtotal, 6.875m));
        Assert.Equal(4.26m, subtotal + SaleMath.Tax(subtotal, 6.875m));
    }

    [Fact]
    public void EachLineIsRoundedBeforeAdding()
    {
        // 10% off 3.99 = 3.591 -> 3.59, twice = 7.18 (unrounded would be 7.182).
        Assert.Equal(7.18m, SaleMath.Subtotal(new[] { Line(3.99m, 1, 10), Line(3.99m, 1, 10) }));
        Assert.Equal(7.18m, SaleMath.LineTotal(Line(3.99m, 2, 10)));  // 7.182 -> 7.18
    }

    [Fact]
    public void HalfACentRoundsUpLikeATill()
    {
        Assert.Equal(0.13m, SaleMath.Cents(0.125m));   // Math.Round's default would give 0.12
        Assert.Equal(0.63m, SaleMath.Tax(10m, 6.25m));  // 0.625
    }

    [Fact]
    public void FullDiscountAndNoTaxAreZero()
    {
        Assert.Equal(0m, SaleMath.LineTotal(Line(4.99m, 3, 100)));
        Assert.Equal(0m, SaleMath.Tax(12.34m, 0m));
    }
}

[Collection("DataDir")]
public class CheckoutMoneyTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "comicpos-test-" + Guid.NewGuid().ToString("N"));
    private ComicDbContext _db;

    public CheckoutMoneyTests()
    {
        Environment.SetEnvironmentVariable("COMICPOS_DATA_DIR", _dir);
        _db = new ComicDbContext();
        _db.Database.EnsureCreated();
        _db.Covers.AddRange(
            new Cover { Barcode = "111", CoverLetter = "A", Price = 3.99m, StockQuantity = 5, Issue = new Issue { IssueNumber = 1, Series = new Series { Name = "BATMAN" } } },
            new Cover { Barcode = "222", CoverLetter = "A", Price = 4.99m, StockQuantity = 1, Issue = new Issue { IssueNumber = 2, Series = new Series { Name = "ROBIN" } } });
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
    private int Stock(string barcode) => _db.Covers.Single(c => c.Barcode == barcode).StockQuantity;
    private int CustomerId => _db.Customers.Single().Id;

    [Fact]
    public void ASaleTakesStockAndAVoidPutsBackExactlyThatMuch()
    {
        var checkout = Checkout();
        var sale = checkout.StartSale();
        checkout.ScanItem(sale, "111", 2);
        checkout.ScanItem(sale, "222", 3);              // oversold: only 1 on the shelf
        checkout.CompleteSale(sale);
        Assert.Equal((3, -2), (Stock("111"), Stock("222")));

        checkout.VoidSale(sale.Id);
        Assert.Equal((5, 1), (Stock("111"), Stock("222")));
        Assert.Throws<InvalidOperationException>(() => checkout.VoidSale(sale.Id));  // no double restock
        Assert.Equal((5, 1), (Stock("111"), Stock("222")));
    }

    [Fact]
    public void ScanningTheSameBookTwiceIsOneLine()
    {
        var checkout = Checkout();
        var sale = checkout.StartSale();
        checkout.ScanItem(sale, "111");
        checkout.ScanItem(sale, "111");
        Assert.Equal(2, Assert.Single(sale.Lines).Quantity);
        Assert.False(checkout.ScanItem(sale, "nope"));
    }

    [Fact]
    public void StoreCreditCantBeOverspentNegativeOrUsedByAWalkIn()
    {
        var customers = new CustomerService(_db);
        customers.AdjustStoreCredit(CustomerId, 10m, "Trade-in");
        var checkout = Checkout();

        var walkIn = checkout.StartSale();
        Assert.Throws<InvalidOperationException>(() => checkout.ApplyStoreCredit(walkIn, 1m));

        var sale = checkout.StartSale(CustomerId);
        Assert.Throws<InvalidOperationException>(() => checkout.ApplyStoreCredit(sale, 10.01m));
        Assert.Throws<InvalidOperationException>(() => checkout.ApplyStoreCredit(sale, -1m));
        Assert.Equal(0m, sale.StoreCreditUsed);
        checkout.ApplyStoreCredit(sale, 10m);            // all of it is fine
        Assert.Equal(10m, sale.StoreCreditUsed);
    }

    [Fact]
    public void StoreCreditIsTakenOnTheSaleAndGivenBackOnAVoid()
    {
        var customers = new CustomerService(_db);
        customers.AdjustStoreCredit(CustomerId, 10m, "Trade-in");
        var checkout = Checkout();
        var sale = checkout.StartSale(CustomerId);
        checkout.ScanItem(sale, "111");
        checkout.ApplyStoreCredit(sale, 4.26m);
        checkout.CompleteSale(sale);
        Assert.Equal(5.74m, customers.GetStoreCreditBalance(CustomerId));

        checkout.VoidSale(sale.Id);
        Assert.Equal(10m, customers.GetStoreCreditBalance(CustomerId));
        Assert.All(customers.GetStoreCreditHistory(CustomerId).Where(t => t.SaleId != null), t => Assert.Equal(sale.Id, t.SaleId));
    }

    [Fact]
    public void BuyingAHeldBookClosesTheHoldAndAVoidReopensIt()
    {
        var issueId = _db.Covers.Single(c => c.Barcode == "111").IssueId;
        _db.IssueHolds.Add(new IssueHold { CustomerId = CustomerId, IssueId = issueId, CoverLetter = "A" });
        _db.SaveChanges();
        var checkout = Checkout();
        var sale = checkout.StartSale(CustomerId);
        checkout.ScanItem(sale, "111");
        checkout.CompleteSale(sale);
        Assert.True(_db.IssueHolds.Single().IsFulfilled);

        checkout.VoidSale(sale.Id);
        Assert.False(_db.IssueHolds.Single().IsFulfilled);
    }

    // There's no Restore button: restoring is stopping Comic POS and copying a
    // backup over comic_pos.db. This is that, start to finish.
    [Fact]
    public void ABackupCopiedBackOverTheDatabaseBringsTheSalesBack()
    {
        var customers = new CustomerService(_db);
        customers.AdjustStoreCredit(CustomerId, 10m, "Trade-in");
        var checkout = Checkout();
        var sale = checkout.StartSale(CustomerId);
        checkout.ScanItem(sale, "111", 2);
        checkout.ApplyStoreCredit(sale, 5m);
        checkout.CompleteSale(sale);
        var saleId = sale.Id;

        var backup = new BackupService(_db).BackupNow();
        Assert.StartsWith(Path.Combine(_dir, "Backups"), backup);

        checkout.VoidSale(saleId);                          // the "mistake" after the backup
        _db.Dispose();
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        File.Copy(backup, Path.Combine(_dir, "comic_pos.db"), overwrite: true);

        _db = new ComicDbContext();
        var restored = _db.Sales.Single(s => s.Id == saleId);
        Assert.False(restored.IsVoided);
        Assert.Equal(3, Stock("111"));
        Assert.Equal(5m, new CustomerService(_db).GetStoreCreditBalance(CustomerId));
    }
}
