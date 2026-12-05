using ComicPos.Core.Models;
using ComicPos.Data;
using Xunit;

namespace ComicPos.Tests;

// A customer's standing discount at checkout (2026-12-04).
[Collection("DataDir")]
public class CustomerDiscountTests
{
    [Fact]
    public void StandingDiscountFollowsTheCustomerButNotHandChangedLines()
    {
        var dir = Path.Combine(Path.GetTempPath(), "comicpos-test-" + Guid.NewGuid().ToString("N"));
        Environment.SetEnvironmentVariable("COMICPOS_DATA_DIR", dir);
        try
        {
            using var db = new ComicDbContext();
            db.Database.EnsureCreated();
            db.Covers.AddRange(
                new Cover { Barcode = "1", CoverLetter = "A", Price = 5m, Issue = new Issue { IssueNumber = 1, Series = new Series { Name = "BATMAN" } } },
                new Cover { Barcode = "2", CoverLetter = "A", Price = 5m, Issue = new Issue { IssueNumber = 2, Series = new Series { Name = "ROBIN" } } });
            var regular = new Customer { Name = "Regular", DiscountPercent = 10m };
            var other = new Customer { Name = "Other" };
            db.Customers.AddRange(regular, other);
            db.SaveChanges();

            var checkout = new CheckoutService(db, new InventoryService(db), new CustomerService(db));
            var sale = checkout.StartSale();
            checkout.ScanItem(sale, "1");
            Assert.Equal(0m, sale.Lines[0].DiscountPercent);        // walk-in

            checkout.SetCustomer(sale, regular.Id);
            Assert.Equal(10m, sale.Lines[0].DiscountPercent);       // picked after the scan
            checkout.ScanItem(sale, "2");
            Assert.Equal(10m, sale.Lines[1].DiscountPercent);       // scanned after the pick

            sale.Lines[1].DiscountPercent = 25m;                     // changed by hand at the register
            checkout.SetCustomer(sale, other.Id);
            Assert.Equal(0m, sale.Lines[0].DiscountPercent);
            Assert.Equal(25m, sale.Lines[1].DiscountPercent);
        }
        finally
        {
            Environment.SetEnvironmentVariable("COMICPOS_DATA_DIR", null);
            Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
            try { Directory.Delete(dir, true); } catch (IOException) { }
        }
    }
}
