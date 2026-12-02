using ComicPos.Core.Models;
using ComicPos.Data;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace ComicPos.Tests;

// The live bug (Repair 2026-12-02): moving THOR #800 to its own volume's
// series kept the issue but deleted its 9 covers.
public class IssueMoveTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)] // a series merge deletes the emptied series right after
    public void MovingAnIssueToAnotherSeriesKeepsItsCovers(bool deleteOldSeries)
    {
        var dir = Path.Combine(Path.GetTempPath(), "comicpos-test-" + Guid.NewGuid().ToString("N"));
        Environment.SetEnvironmentVariable("COMICPOS_DATA_DIR", dir);
        try
        {
            using (var db = new ComicDbContext())
            {
                db.Database.EnsureCreated();
                var issue = new Issue { IssueNumber = 800, Covers = { new Cover { Barcode = "1", CoverLetter = "A" }, new Cover { Barcode = "2", CoverLetter = "B" } } };
                db.AllSeries.AddRange(new Series { Name = "THOR", StartYear = 2020, Issues = { issue } }, new Series { Name = "THOR", StartYear = 2025 });
                db.SaveChanges();
            }
            using (var db = new ComicDbContext())
            {
                var all = db.AllSeries.Include(s => s.Issues).ThenInclude(i => i.Covers).OrderBy(s => s.StartYear).ToList();
                AutoFetchService.MoveIssue(all[0].Issues[0], all[1]);
                if (deleteOldSeries) db.AllSeries.Remove(all[0]);
                db.SaveChanges();
            }
            using (var db = new ComicDbContext())
            {
                var moved = db.Issues.Include(i => i.Covers).Include(i => i.Series).Single();
                Assert.Equal(2025, moved.Series.StartYear);
                Assert.Equal(2, moved.Covers.Count);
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
