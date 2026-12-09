using ComicPos.Core.Models;
using ComicPos.Data;
using Xunit;

namespace ComicPos.Tests;

// End of Day / Sales Reports money math (2026-12-04).
[Collection("DataDir")]
public class SalesReportTests
{
    [Fact]
    public void SplitsCashFromCardAndBalancesTheDrawer()
    {
        var dir = Path.Combine(Path.GetTempPath(), "comicpos-test-" + Guid.NewGuid().ToString("N"));
        Environment.SetEnvironmentVariable("COMICPOS_DATA_DIR", dir);
        try
        {
            var day = new DateTime(2026, 12, 4);
            using (var db = new ComicDbContext())
            {
                db.Database.EnsureCreated();
                var single = new Cover { Barcode = "1", CoverLetter = "A", Issue = new Issue { IssueNumber = 1, Publisher = "DC COMICS", Type = IssueType.SingleIssue, Series = new Series { Name = "BATMAN" } } };
                var trade = new Cover { Barcode = "2", CoverLetter = "A", Issue = new Issue { IssueNumber = 1, Publisher = "Marvel", Type = IssueType.CollectedEdition, Series = new Series { Name = "X-MEN TP" } } };
                Sale S(int hour, Cover c, int qty, decimal price, string? method, decimal cash, bool voided = false) => new()
                {
                    SoldAt = day.AddHours(hour), PaymentMethod = method, CashAmount = cash, Tax = method == null ? null : price * qty * 0.1m, IsVoided = voided,
                    Lines = { new SaleLine { Cover = c, Quantity = qty, PriceEach = price } }
                };
                db.Sales.AddRange(
                    S(10, single, 2, 5m, "Cash", 11m),            // $10 + $1 tax, all cash
                    S(11, trade, 1, 20m, "Card", 0m),             // $20 + $2 tax on card
                    S(12, single, 1, 10m, "Split", 5m),           // $10 + $1: $5 cash, $6 card
                    S(13, single, 1, 4m, null, 0m),               // before payments were saved
                    S(14, trade, 1, 50m, "Cash", 55m, voided: true),
                    S(33, single, 1, 99m, "Cash", 99m));          // the next day: not in this report
                db.DrawerCounts.Add(new DrawerCount { CountedAt = day.AddHours(-6), IsClose = true, Twenties = 5 });        // yesterday's close: today's $100 opening
                db.DrawerCounts.Add(new DrawerCount { CountedAt = day.AddHours(8), Twenties = 9 });                         // an old-style opening count: ignored
                db.DrawerCounts.Add(new DrawerCount { CountedAt = day.AddHours(18), IsClose = true, Twenties = 5, Tens = 1, Fives = 1, Coins = 0.5m }); // $115.50
                db.SaveChanges();
            }

            using (var db = new ComicDbContext())
            {
                var reports = new SalesReportService(db);
                var s = reports.Summarize(day, day.AddDays(1));
                Assert.Equal(4, s.Sales);
                Assert.Equal(5, s.Items);
                Assert.Equal(1, s.Trades);
                Assert.Equal(44m, s.Revenue);
                Assert.Equal(4m, s.Tax);
                Assert.Equal(16m, s.Cash);
                Assert.Equal(28m, s.Card);
                Assert.Equal(4m, s.NotRecorded);
                Assert.Equal(1, s.Voided);
                Assert.Equal(new[] { "DC", "Marvel" }, s.ByPublisher.Select(r => r.Label));

                var drawer = reports.GetDrawerDay(DateOnly.FromDateTime(day));
                Assert.Equal(116m, drawer.Expected);      // $100 float + $16 cash sales
                Assert.Equal(-0.5m, drawer.OverShort);    // counted $115.50

                var next = reports.GetDrawerDay(DateOnly.FromDateTime(day.AddDays(1)));
                Assert.Equal(115.50m, next.Open?.Total);  // tonight's close opens tomorrow
                Assert.Null(next.Close);
            }
        }
        finally
        {
            Environment.SetEnvironmentVariable("COMICPOS_DATA_DIR", null);
            Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
            try { Directory.Delete(dir, true); } catch (IOException) { }
        }
    }
}
