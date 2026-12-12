using ComicPos.Core.Models;
using ComicPos.Data;
using Xunit;

namespace ComicPos.Tests;

// 2026-12-11: pull boxes (what's waiting, per customer) and hold deposits.
[Collection("DataDir")]
public class PullBoxTests
{
    [Fact]
    public void PullBoxListsUnboughtBooksAndDepositsBecomeCredit()
    {
        var dir = Path.Combine(Path.GetTempPath(), "comicpos-test-" + Guid.NewGuid().ToString("N"));
        Environment.SetEnvironmentVariable("COMICPOS_DATA_DIR", dir);
        try
        {
            var today = DateOnly.FromDateTime(DateTime.Today);
            int patId, holdId;
            using (var db = new ComicDbContext())
            {
                db.Database.EnsureCreated();
                var pat = new Customer { Name = "Pat" };
                var series = new Series { Name = "SAGA", StartYear = 2012, Issues =
                {
                    new Issue { IssueNumber = 70, ReleaseDate = today.AddDays(-40), Covers = { new Cover { Barcode = "70A", CoverLetter = "A", Price = 3.99m } } },
                    new Issue { IssueNumber = 71, ReleaseDate = today.AddDays(-12), Covers = { new Cover { Barcode = "71A", CoverLetter = "A", Price = 4.99m } } },
                    new Issue { IssueNumber = 72, ReleaseDate = today.AddDays(20), Covers = { new Cover { Barcode = "72A", CoverLetter = "A", Price = 4.99m } } }, // not out yet
                    new Issue { IssueNumber = 60, ReleaseDate = today.AddDays(-200), Covers = { new Cover { Barcode = "60A", CoverLetter = "A", Price = 3.99m } } }, // too old
                } };
                db.AddRange(pat, series);
                db.SaveChanges();
                patId = pat.Id;
                db.PullListEntries.Add(new PullListEntry { CustomerId = pat.Id, SeriesId = series.Id, PreferredCoverLetter = "A", IsActive = true });
                var hold = new IssueHold { CustomerId = pat.Id, IssueId = series.Issues[2].Id, CoverLetter = "A" };
                db.IssueHolds.Add(hold);
                db.SaveChanges();
                holdId = hold.Id;
            }
            using (var db = new ComicDbContext())
            {
                var pulls = new PullListService(db);
                var box = pulls.GetPullBoxes().Single();
                Assert.Equal(new[] { 70f, 71f }, box.Books.Select(b => b.Cover.Issue.IssueNumber).ToArray()); // oldest first
                Assert.Equal(40, box.OldestDays);
                Assert.Equal(8.98m, box.Value);

                var customers = new CustomerService(db);
                var checkout = new CheckoutService(db, new InventoryService(db), customers);
                var sale = checkout.StartSale(patId);
                Assert.True(checkout.ScanItem(sale, "70A"));
                checkout.CompleteSale(sale);
                Assert.Equal(new[] { 71f }, pulls.GetPullBoxes().Single().Books.Select(b => b.Cover.Issue.IssueNumber).ToArray());

                // A $5 deposit: cash in the drawer, credit on the account, not a "sale".
                checkout.SellStoreCredit(patId, 5m, "Cash", "Deposit: SAGA #72", "Admin");
                new IssueHoldService(db).RecordDeposit(holdId, 5m);
                Assert.Equal(5m, customers.GetStoreCreditBalance(patId));
                Assert.Equal(5m, db.IssueHolds.Find(holdId)!.DepositAmount);
                var report = new SalesReportService(db).Summarize(DateTime.Today, DateTime.Today.AddDays(1));
                Assert.Equal(1, report.Sales);
                Assert.Equal(3.99m, report.Revenue);
                Assert.Equal(5m, report.Cash - sale.CashAmount);
                Assert.Throws<InvalidOperationException>(() => checkout.SellStoreCredit(patId, 0m, "Cash", "x"));
            }
        }
        finally
        {
            Environment.SetEnvironmentVariable("COMICPOS_DATA_DIR", null);
            try { Directory.Delete(dir, true); } catch { }
        }
    }
}
