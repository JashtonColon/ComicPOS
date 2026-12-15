using ComicPos.Core.Models;
using ComicPos.Data;
using Xunit;

namespace ComicPos.Tests;

// 2026-12-15: a sale is dated when it's paid for (not when its empty cart was
// made), and voiding a hold deposit takes it off the hold too.
[Collection("DataDir")]
public class ParkAndDepositVoidTests
{
    [Fact]
    public void SaleIsDatedWhenCompletedAndVoidedDepositLeavesTheHold()
    {
        var dir = Path.Combine(Path.GetTempPath(), "comicpos-test-" + Guid.NewGuid().ToString("N"));
        Environment.SetEnvironmentVariable("COMICPOS_DATA_DIR", dir);
        try
        {
            int patId, holdId;
            using (var db = new ComicDbContext())
            {
                db.Database.EnsureCreated();
                var pat = new Customer { Name = "Pat" };
                var series = new Series { Name = "SAGA", StartYear = 2012, Issues =
                {
                    new Issue { IssueNumber = 72, Covers = { new Cover { Barcode = "72A", CoverLetter = "A", Price = 4.99m, StockQuantity = 3 } } },
                } };
                db.AddRange(pat, series);
                db.SaveChanges();
                patId = pat.Id;
                var hold = new IssueHold { CustomerId = pat.Id, IssueId = series.Issues[0].Id, CoverLetter = "A" };
                db.IssueHolds.Add(hold);
                db.SaveChanges();
                holdId = hold.Id;
            }
            using (var db = new ComicDbContext())
            {
                var customers = new CustomerService(db);
                var checkout = new CheckoutService(db, new InventoryService(db), customers);

                // The cart was started last night (the register tab stayed open);
                // it's paid for now, so it belongs to today.
                var sale = checkout.StartSale();
                sale.SoldAt = DateTime.Now.AddDays(-1);
                Assert.True(checkout.ScanItem(sale, "72A"));
                checkout.CompleteSale(sale);
                Assert.True(sale.SoldAt > DateTime.Now.AddMinutes(-1));

                // Two deposits, one voided: the hold shows only the one still paid.
                var holds = new IssueHoldService(db);
                var first = checkout.SellStoreCredit(patId, 5m, "Cash", "Deposit: SAGA #72", "Admin", holdId);
                holds.RecordDeposit(holdId, 5m);
                checkout.SellStoreCredit(patId, 3m, "Card", "Deposit: SAGA #72", "Admin", holdId);
                holds.RecordDeposit(holdId, 3m);
                Assert.Equal(8m, db.IssueHolds.Find(holdId)!.DepositAmount);

                checkout.VoidSale(first.Id);
                Assert.Equal(3m, db.IssueHolds.Find(holdId)!.DepositAmount);
                Assert.Equal(3m, customers.GetStoreCreditBalance(patId));

                // A gift card (no hold) voids without touching any hold.
                var gift = checkout.SellStoreCredit(patId, 10m, "Cash", "Gift card");
                checkout.VoidSale(gift.Id);
                Assert.Equal(3m, db.IssueHolds.Find(holdId)!.DepositAmount);
            }
        }
        finally
        {
            Environment.SetEnvironmentVariable("COMICPOS_DATA_DIR", null);
            try { Directory.Delete(dir, true); } catch { }
        }
    }

    [Fact]
    public void SameCreditCantBeSpentTwice()
    {
        var dir = Path.Combine(Path.GetTempPath(), "comicpos-test-" + Guid.NewGuid().ToString("N"));
        Environment.SetEnvironmentVariable("COMICPOS_DATA_DIR", dir);
        try
        {
            int patId;
            using (var db = new ComicDbContext())
            {
                db.Database.EnsureCreated();
                var pat = new Customer { Name = "Pat" };
                db.AddRange(pat, new Series { Name = "SAGA", StartYear = 2012, Issues =
                {
                    new Issue { IssueNumber = 1, Covers = { new Cover { Barcode = "1A", CoverLetter = "A", Price = 20m, StockQuantity = 5 } } },
                } });
                db.SaveChanges();
                patId = pat.Id;
            }
            using (var db = new ComicDbContext())
            {
                var customers = new CustomerService(db);
                var checkout = new CheckoutService(db, new InventoryService(db), customers);
                checkout.SellStoreCredit(patId, 10m, "Cash", "Gift card");

                // Two registers each put the whole $10 on a sale.
                var first = checkout.StartSale(patId);
                var second = checkout.StartSale(patId);
                checkout.ScanItem(first, "1A");
                checkout.ScanItem(second, "1A");
                checkout.ApplyStoreCredit(first, 10m);
                checkout.ApplyStoreCredit(second, 10m);

                checkout.CompleteSale(first);
                Assert.Throws<InvalidOperationException>(() => checkout.CompleteSale(second));
                Assert.Equal(0m, customers.GetStoreCreditBalance(patId));
                Assert.Equal(4, db.Covers.Single().StockQuantity); // the refused sale took no stock
            }
        }
        finally
        {
            Environment.SetEnvironmentVariable("COMICPOS_DATA_DIR", null);
            try { Directory.Delete(dir, true); } catch { }
        }
    }
}
