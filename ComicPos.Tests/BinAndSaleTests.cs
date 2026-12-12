using ComicPos.Core.Models;
using ComicPos.Data;
using Xunit;

namespace ComicPos.Tests;

// Discount bin and sale day (2026-12-12): the biggest discount wins, nothing stacks.
[Collection("DataDir")]
public class BinAndSaleTests
{
    [Fact]
    public void BinSaleAndCustomerDiscountsTakeTheBiggest()
    {
        var dir = Path.Combine(Path.GetTempPath(), "comicpos-test-" + Guid.NewGuid().ToString("N"));
        Environment.SetEnvironmentVariable("COMICPOS_DATA_DIR", dir);
        try
        {
            using var db = new ComicDbContext();
            db.Database.EnsureCreated();
            db.Covers.AddRange(
                new Cover { Barcode = "OLD", CoverLetter = "A", Price = 5m, StockQuantity = 2, Issue = new Issue { IssueNumber = 1, Series = new Series { Name = "OLD BOOK" } } },
                new Cover { Barcode = "NEW", CoverLetter = "A", Price = 5m, StockQuantity = 2, Issue = new Issue { IssueNumber = 9, Series = new Series { Name = "NEW BOOK" } } });
            db.Figures.Add(new Figure { Barcode = "FIG", Name = "Statue", Price = 20m });
            var regular = new Customer { Name = "Regular", DiscountPercent = 50m };
            db.Customers.Add(regular);
            db.SaveChanges();

            var inventory = new InventoryService(db);
            Assert.Null(inventory.SetInBin("  ", true));             // blank barcode marks nothing
            Assert.Null(inventory.SetInBin("NOPE", true));
            Assert.True(inventory.SetInBin(" OLD ", true)!.InBin);

            var settings = new StoreSettingsService();
            var s = settings.Load();
            s.BinDiscountPercent = 40m;
            s.SalePercent = 20m;
            s.SaleFrom = DateTime.Today.AddDays(-3);
            s.SaleTo = DateTime.Today.AddDays(-1);                    // the sale is over
            settings.Save(s);

            var checkout = new CheckoutService(db, inventory, new CustomerService(db), settings);
            var sale = checkout.StartSale();
            checkout.ScanItem(sale, "OLD");
            checkout.ScanItem(sale, "NEW");
            Assert.Equal(40m, sale.Lines[0].DiscountPercent);        // bin
            Assert.Equal(0m, sale.Lines[1].DiscountPercent);         // no sale today

            s.SaleTo = DateTime.Today;                                // the last sale day is today
            settings.Save(s);
            sale = checkout.StartSale();
            checkout.ScanItem(sale, "OLD");
            checkout.ScanItem(sale, "NEW");
            checkout.ScanItem(sale, "FIG");
            Assert.Equal(40m, sale.Lines[0].DiscountPercent);        // bin beats the sale, no stacking
            Assert.Equal(20m, sale.Lines[1].DiscountPercent);        // sale
            Assert.Equal(0m, sale.Lines[2].DiscountPercent);         // figures aren't in the sale

            checkout.SetCustomer(sale, regular.Id);
            Assert.All(sale.Lines, l => Assert.Equal(50m, l.DiscountPercent)); // the customer's 50% is bigger
            sale.Lines[1].DiscountPercent = 30m;                      // changed by hand
            checkout.SetCustomer(sale, null);
            Assert.Equal(40m, sale.Lines[0].DiscountPercent);        // back to the bin discount
            Assert.Equal(30m, sale.Lines[1].DiscountPercent);        // hand change kept
            Assert.Equal(0m, sale.Lines[2].DiscountPercent);

            inventory.SetInBin("OLD", false);                         // back on the shelf
            sale = checkout.StartSale();
            checkout.ScanItem(sale, "OLD");
            Assert.Equal(20m, sale.Lines[0].DiscountPercent);
        }
        finally
        {
            Environment.SetEnvironmentVariable("COMICPOS_DATA_DIR", null);
            Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
            try { Directory.Delete(dir, true); } catch (IOException) { }
        }
    }
}
