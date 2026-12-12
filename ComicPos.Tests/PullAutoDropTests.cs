using ComicPos.Core.Models;
using ComicPos.Data;
using Xunit;

namespace ComicPos.Tests;

// 2026-12-12: pulls on quiet series turn off by themselves, series known for
// long breaks get longer, and a dropped pull comes back when the series does.
[Collection("DataDir")]
public class PullAutoDropTests
{
    static DateOnly D(int y, int m) => new(y, m, 1);

    [Fact]
    public void QuietMeansNothingAheadAndLongerThanItsOwnBreaks()
    {
        var today = D(2026, 12);
        var monthly = new[] { D(2025, 1), D(2025, 2), D(2025, 3) };
        Assert.True(PullListService.IsQuiet(monthly, today));               // 21 months since #3
        Assert.False(PullListService.IsQuiet(new[] { D(2026, 9) }, today)); // 3 months: not yet
        Assert.False(PullListService.IsQuiet(new[] { D(2025, 1), D(2027, 1) }, today)); // one is listed ahead
        Assert.False(PullListService.IsQuiet(Array.Empty<DateOnly>(), today));
        // Took a year off once (2023-2024): 3x that = 3 years, so 2 quiet years is still a break.
        Assert.False(PullListService.IsQuiet(new[] { D(2023, 1), D(2024, 1), D(2024, 2) }, today));
    }

    [Fact]
    public void DropsThenComesBackWhenANewIssueIsListed()
    {
        var dir = Path.Combine(Path.GetTempPath(), "comicpos-test-" + Guid.NewGuid().ToString("N"));
        Environment.SetEnvironmentVariable("COMICPOS_DATA_DIR", dir);
        try
        {
            int seriesId, customerId;
            using (var db = new ComicDbContext())
            {
                db.Database.EnsureCreated();
                var s = new Series { Name = "QUIET BOOK", StartYear = 2024, Issues = { new Issue { IssueNumber = 1, ReleaseDate = D(2025, 1) } } };
                var c = new Customer { Name = "Devon" };
                db.AddRange(s, c);
                db.SaveChanges();
                seriesId = s.Id; customerId = c.Id;
                new PullListService(db).AddToPullList(c.Id, s.Id, "A");
            }
            using (var db = new ComicDbContext())
            {
                var pulls = new PullListService(db);
                Assert.Single(pulls.AutoDropQuietSeries(new DateTime(2026, 12, 12)));
                Assert.Empty(pulls.GetForCustomer(customerId));
                Assert.Single(pulls.GetAutoDropped(customerId));
                Assert.Empty(pulls.AutoDropQuietSeries(new DateTime(2026, 12, 13))); // nothing new: stays off

                db.Issues.Add(new Issue { SeriesId = seriesId, IssueNumber = 2, ReleaseDate = D(2027, 2) });
                db.SaveChanges();
                Assert.StartsWith("Back on", Assert.Single(pulls.AutoDropQuietSeries(new DateTime(2026, 12, 14))));
                Assert.Single(pulls.GetForCustomer(customerId));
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
