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

    // Sale day by kind (2026-12-20): front-bin singles, trades, bin books and
    // loose quick-button back issues each get their own %; nothing stacks.
    [Fact]
    public void SaleDayGivesEachKindItsOwnPercent()
    {
        var dir = Path.Combine(Path.GetTempPath(), "comicpos-test-" + Guid.NewGuid().ToString("N"));
        Environment.SetEnvironmentVariable("COMICPOS_DATA_DIR", dir);
        try
        {
            using var db = new ComicDbContext();
            db.Database.EnsureCreated();
            db.Covers.AddRange(
                new Cover { Barcode = "FRONT", CoverLetter = "A", Price = 5m, StockQuantity = 2, Issue = new Issue { IssueNumber = 1, Series = new Series { Name = "FRONT BOOK" } } },
                new Cover { Barcode = "TRADE", CoverLetter = "A", Price = 20m, StockQuantity = 2, Issue = new Issue { IssueNumber = 1, Type = IssueType.CollectedEdition, Series = new Series { Name = "A TRADE" } } },
                new Cover { Barcode = "BIN", CoverLetter = "A", Price = 5m, StockQuantity = 2, InBin = true, Issue = new Issue { IssueNumber = 2, Series = new Series { Name = "BIN BOOK" } } });
            var regular = new Customer { Name = "Regular", DiscountPercent = 15m };
            db.Customers.Add(regular);
            db.SaveChanges();

            var settings = new StoreSettingsService();
            var s = settings.Load();
            s.BinDiscountPercent = 40m;
            s.SalePercent = 10m;          // front bin
            s.SaleTradePercent = 25m;
            s.SaleBinPercent = 50m;
            s.SaleLoosePercent = 30m;
            s.SaleFrom = DateTime.Today;
            s.SaleTo = DateTime.Today;
            settings.Save(s);

            var inventory = new InventoryService(db);
            var checkout = new CheckoutService(db, inventory, new CustomerService(db), settings);
            var sale = checkout.StartSale();
            checkout.ScanItem(sale, "FRONT");
            checkout.ScanItem(sale, "TRADE");
            checkout.ScanItem(sale, "BIN");
            checkout.AddMiscItem(sale, "Back issue", 2m);
            checkout.AddMiscItem(sale, "Dollar bin comic", 1m);
            checkout.AddMiscItem(sale, "Snack", 2m);
            Assert.Equal(new[] { 10m, 25m, 50m, 30m, 30m, 0m }, sale.Lines.Select(l => l.DiscountPercent));

            checkout.SetCustomer(sale, regular.Id);  // 15% beats front bin only
            Assert.Equal(new[] { 15m, 25m, 50m, 30m, 30m, 15m }, sale.Lines.Select(l => l.DiscountPercent));

            s.SaleBinPercent = 20m;                  // below the everyday bin 40%: the bigger one wins
            s.SaleFrom = s.SaleTo = DateTime.Today.AddDays(-1); // and the sale is over
            settings.Save(s);
            sale = checkout.StartSale();
            checkout.ScanItem(sale, "BIN");
            checkout.ScanItem(sale, "TRADE");
            checkout.AddMiscItem(sale, "Back issue", 2m);
            Assert.Equal(new[] { 40m, 0m, 0m }, sale.Lines.Select(l => l.DiscountPercent));

            // Quick items ticked in Settings replace the "back issue"/"comic" name rule.
            s.SaleQuickItems = new() { "Snack" };
            s.SaleFrom = s.SaleTo = DateTime.Today;
            settings.Save(s);
            sale = checkout.StartSale();
            checkout.AddMiscItem(sale, "Back issue", 2m);
            checkout.AddMiscItem(sale, "snack", 2m);
            Assert.Equal(new[] { 0m, 30m }, sale.Lines.Select(l => l.DiscountPercent));
            s.SaleQuickItems = null;

            // Settings from before the split (no trade/bin %): both follow the one sale %.
            s.SaleTradePercent = s.SaleBinPercent = null;
            s.SaleLoosePercent = 0m;
            s.SalePercent = 45m;
            s.SaleFrom = s.SaleTo = DateTime.Today;
            settings.Save(s);
            sale = checkout.StartSale();
            checkout.ScanItem(sale, "TRADE");
            checkout.ScanItem(sale, "BIN");
            checkout.AddMiscItem(sale, "Back issue", 2m);
            Assert.Equal(new[] { 45m, 45m, 0m }, sale.Lines.Select(l => l.DiscountPercent));
        }
        finally
        {
            Environment.SetEnvironmentVariable("COMICPOS_DATA_DIR", null);
            Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
            try { Directory.Delete(dir, true); } catch (IOException) { }
        }
    }
}
