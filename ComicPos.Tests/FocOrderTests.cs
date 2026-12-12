using ComicPos.Core.Models;
using ComicPos.Data;
using Xunit;

namespace ComicPos.Tests;

// 2026-12-11: the FOC report suggests an order per cover = pulls + open holds +
// copies the series usually sells to people who don't pull it.
[Collection("DataDir")]
public class FocOrderTests
{
    [Fact]
    public void OrderAddsHoldsAndShelfCopies()
    {
        var dir = Path.Combine(Path.GetTempPath(), "comicpos-test-" + Guid.NewGuid().ToString("N"));
        Environment.SetEnvironmentVariable("COMICPOS_DATA_DIR", dir);
        try
        {
            var today = DateOnly.FromDateTime(DateTime.Now);
            using (var db = new ComicDbContext())
            {
                db.Database.EnsureCreated();
                var puller = new Customer { Name = "Pat Puller" };
                var walkIn = new Customer { Name = "Walt Walkin" };
                var other = new Customer { Name = "Holly Holder" };
                Issue Past(int n, int daysAgo) => new() { IssueNumber = n, ReleaseDate = today.AddDays(-daysAgo), Covers = { new Cover { Barcode = $"S{n}", CoverLetter = "A", Price = 4m } } };
                var saga = new Series { Name = "SAGA", StartYear = 2012, Issues = { Past(1, 60), Past(2, 40), Past(3, 20) } };
                saga.Issues.Add(new Issue { IssueNumber = 4, FocDate = today.AddDays(5), ReleaseDate = today.AddDays(30), Covers = { new Cover { Barcode = "S4A", CoverLetter = "A" }, new Cover { Barcode = "S4B", CoverLetter = "B" } } });
                var lonely = new Series { Name = "ONE SHOT", StartYear = 2026, Issues = { new Issue { IssueNumber = 1, FocDate = today.AddDays(5), Covers = { new Cover { Barcode = "O1", CoverLetter = "A" } } } } };
                var stale = new Series { Name = "STALE", StartYear = 2026, Issues = { new Issue { IssueNumber = 1, ReleaseDate = today.AddDays(-50), Covers = { new Cover { Barcode = "X1", CoverLetter = "A", StockQuantity = 4 } } } } };
                db.AddRange(puller, walkIn, other, saga, lonely, stale);
                db.SaveChanges();
                db.PullListEntries.Add(new PullListEntry { CustomerId = puller.Id, SeriesId = saga.Id, PreferredCoverLetter = "A", Quantity = 1, IsActive = true });

                Cover C(int n) => saga.Issues.Single(i => i.IssueNumber == n).Covers.Single();
                Sale Sold(Customer? who, Cover c, int qty, bool voided = false) => new() { CustomerId = who?.Id, IsVoided = voided, Lines = { new SaleLine { CoverId = c.Id, Quantity = qty, PriceEach = 4m } } };
                db.Sales.AddRange(
                    Sold(puller, C(1), 1), Sold(puller, C(2), 1), Sold(puller, C(3), 1), // pull-box copies: not shelf
                    Sold(walkIn, C(1), 3), Sold(null, C(2), 2), Sold(null, C(3), 2),   // 7 off the shelf...
                    Sold(null, C(3), -1),                                                 // ...minus a return = 6, over 3 issues = 2
                    Sold(null, C(2), 5, voided: true));                                   // voided: ignored
                db.IssueHolds.Add(new IssueHold { CustomerId = other.Id, IssueId = saga.Issues.Single(i => i.IssueNumber == 4).Id, CoverLetter = "B" });
                db.IssueHolds.Add(new IssueHold { CustomerId = other.Id, IssueId = lonely.Issues[0].Id, CoverLetter = "A", Quantity = 2 });
                db.IssueHolds.Add(new IssueHold { CustomerId = other.Id, IssueId = stale.Issues[0].Id, CoverLetter = "A" });
                db.SaveChanges();
            }
            using (var db = new ComicDbContext())
            {
                var svc = new FocReportService(db);
                var report = svc.GetUpcomingFocReport(30);

                var saga = report.Single(e => e.SeriesName == "SAGA");
                Assert.Equal(new[] { "3x A (1 pull, 2 shelf)", "1x B (1 hold)" }, saga.Order.Select(o => o.ToString()).ToArray());
                Assert.Equal(4, saga.TotalQuantity);

                var special = report.Single(e => e.SeriesName == "ONE SHOT"); // nobody pulls it: the hold alone puts it on the order
                Assert.Equal(2, special.TotalQuantity);

                var left = svc.GetShelfLeftovers().Single(l => l.SeriesName == "STALE");
                Assert.Equal(3, left.LeftOver); // 4 in stock, 1 held
            }
        }
        finally
        {
            Environment.SetEnvironmentVariable("COMICPOS_DATA_DIR", null);
            Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
            try { Directory.Delete(dir, true); } catch { }
        }
    }
}
