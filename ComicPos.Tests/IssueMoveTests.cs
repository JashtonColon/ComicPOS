using ComicPos.Core.Models;
using ComicPos.Data;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace ComicPos.Tests;

// The live bug (Repair 2026-12-02): moving THOR #800 to its own volume's
// series kept the issue but deleted its 9 covers.
// Tests that point COMICPOS_DATA_DIR (process-wide) at a temp database must
// not run in parallel with each other - one collection runs them in turn.
[Collection("DataDir")]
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

public class VolumeUpcOwnerTests
{
    private static Series S(string name, params int[] numbers) => new()
    {
        Name = name,
        Issues = numbers.Select(n => new Issue { IssueNumber = n, Covers = { new Cover { CoverLetter = "A", Barcode = $"761941372228{n:000}11" } } }).ToList()
    };

    // The live bug: one stray JOKER issue under SANTA PRISCA made the barcode
    // "nobody's", so the GCD import started "The Joker (2021)" beside JOKER.
    [Fact]
    public void TheSeriesWithMostOfItsIssuesOwnsAVolumeUpc()
    {
        var joker = S("JOKER", 1, 2, 3);
        Assert.Same(joker, AutoFetchService.SeriesByVolumeUpc(new[] { joker, S("SANTA PRISCA", 4) })["761941372228"]);
    }

    [Fact]
    public void ATieOwnsNothing() =>
        Assert.Empty(AutoFetchService.SeriesByVolumeUpc(new[] { S("JOKER", 1), S("THE JOKER", 2) }));
}

public class SeriesSearchTests
{
    private static readonly IQueryable<Series> All = new[]
    {
        new Series { Name = "BLACK TOWER THE RAVEN CONSPIRACY" }, new Series { Name = "AMAZING SPIDER-MAN" }, new Series { Name = "BATMAN" },
    }.AsQueryable();

    [Theory]
    [InlineData("Black Tower: The Raven", "BLACK TOWER THE RAVEN CONSPIRACY")]
    [InlineData("amazing spiderman", "AMAZING SPIDER-MAN")]
    [InlineData("The Amazing Spider-Man", "AMAZING SPIDER-MAN")]
    public void FindsASeriesWhateverItsPunctuation(string search, string name) =>
        Assert.Equal(name, Assert.Single(InventoryService.NameMatches(All, search)).Name);

    [Fact]
    public void AnEmptySearchListsEverything() => Assert.Equal(3, InventoryService.NameMatches(All, "").Count);
}

// Repair step 2c's clean-up rules, on a throwaway database (no GCD dump or
// archive there, so only the rules that need neither run).
[Collection("DataDir")]
public class CoverAGapCleanupTests
{
    [Fact]
    public void MergesADoubledIssueAndDeletesAnEmptyTwin()
    {
        var dir = Path.Combine(Path.GetTempPath(), "comicpos-test-" + Guid.NewGuid().ToString("N"));
        Environment.SetEnvironmentVariable("COMICPOS_DATA_DIR", dir);
        try
        {
            using (var db = new ComicDbContext())
            {
                db.Database.EnsureCreated();
                db.AllSeries.AddRange(
                    new Series { Name = "DAREDEVIL", StartYear = 2026, Issues =
                    {
                        new Issue { IssueNumber = 1, Covers = { new Cover { Barcode = "75960621282800111", CoverLetter = "A" }, new Cover { Barcode = "75960621282800114", CoverLetter = "B" } } },
                        new Issue { IssueNumber = 1, Covers = { new Cover { Barcode = "75960621282800115", CoverLetter = "B" } } },
                    } },
                    new Series { Name = "Hellraiser Facsimile Edition", StartYear = 2026, Issues = { new Issue { IssueNumber = 1, Covers = { new Cover { Barcode = "84428401348201011", CoverLetter = "A" } } } } },
                    new Series { Name = "Hellraiser (Facsimile Edition)", StartYear = 2026, Issues = { new Issue { IssueNumber = 1 } } });
                db.SaveChanges();
            }
            using (var db = new ComicDbContext())
            {
                var settings = new StoreSettingsService();
                var svc = new AutoFetchService(db, new ComicVineService(settings), new ComicListService(), new ComicadeFocService(),
                    new GcdService(), new MetronService(settings), new LocgService(), settings, new CustomerService(db));
                svc.RepairCoverAGaps(dryRun: false, out var found);
                Assert.Equal(2, found);
            }
            using (var db = new ComicDbContext())
            {
                var dd = db.Issues.Include(i => i.Covers).Where(i => i.Series.Name == "DAREDEVIL").ToList();
                var issue = Assert.Single(dd);
                Assert.Equal(3, issue.Covers.Count);
                Assert.Equal(3, issue.Covers.Select(c => c.CoverLetter).Distinct().Count());
                Assert.Equal(4, db.Covers.Count()); // nothing lost: 3 DAREDEVIL + 1 Hellraiser
                Assert.False(db.AllSeries.Any(s => s.Name == "Hellraiser (Facsimile Edition)"));
                Assert.True(db.AllSeries.Any(s => s.Name == "Hellraiser Facsimile Edition"));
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
