using ComicPos.Core.Models;
using ComicPos.Data;
using Xunit;

namespace ComicPos.Tests;

// The hold picker's search (2026-12-08): "Batman 12" finds issue 12, punctuation
// and case don't matter, newest first.
[Collection("DataDir")]
public class IssueSearchTests
{
    [Fact]
    public void FindsAnIssueBySeriesAndNumber()
    {
        var dir = Path.Combine(Path.GetTempPath(), "comicpos-test-" + Guid.NewGuid().ToString("N"));
        Environment.SetEnvironmentVariable("COMICPOS_DATA_DIR", dir);
        try
        {
            using (var db = new ComicDbContext())
            {
                db.Database.EnsureCreated();
                Issue I(float n, int month) => new() { IssueNumber = n, ReleaseDate = new DateOnly(2026, month, 1) };
                db.AllSeries.AddRange(
                    new Series { Name = "SPIDER-MAN", StartYear = 2024, Issues = { I(1, 1), I(12, 6), I(2, 2) } },
                    new Series { Name = "BATMAN", StartYear = 2025, Issues = { I(12, 3) } });
                // "batman" must put the ongoing BATMAN above a newer omnibus with "batman" inside its name.
                db.AllSeries.Add(new Series { Name = "ABSOLUTE BATMAN OMNIBUS HC", StartYear = 2027, Issues = { new Issue { IssueNumber = 1, Type = IssueType.CollectedEdition, ReleaseDate = new DateOnly(2027, 5, 1) } } });
                db.SaveChanges();
            }

            using (var db = new ComicDbContext())
            {
                var inv = new InventoryService(db);
                Assert.Equal(new float[] { 12, 2, 1 }, inv.SearchIssues("spider man").Select(i => i.IssueNumber));
                var hit = Assert.Single(inv.SearchIssues("Spider-Man #12"));
                Assert.Equal("SPIDER-MAN", hit.Series.Name);
                Assert.Single(inv.SearchIssues("batman 12"));
                Assert.Empty(inv.SearchIssues("batman 13"));
                Assert.Empty(inv.SearchIssues("  "));
                Assert.Equal("BATMAN", inv.SearchIssues("batman")[0].Series.Name);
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
