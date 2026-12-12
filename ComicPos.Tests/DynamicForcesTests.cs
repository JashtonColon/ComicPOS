using ComicPos.Core.Models;
using ComicPos.Data;
using ComicPos.Importers;
using Xunit;

namespace ComicPos.Tests;

// 2026-12-11: Lunar lists Dynamic Forces exclusives ("DF BATMAN & ROBIN YEAR ONE
// DYNAMIC DUOS") under Dynamite, so each became its own fake series beside the real book.
[Collection("DataDir")]
public class DynamicForcesTests
{
    [Theory]
    [InlineData("DF BATMAN #1 SIGNED", "DYNAMITE ENTERTAINMENT", true)]
    [InlineData("DF ABSOLUTE BATMAN #6", "Dynamite", true)]
    [InlineData("DYNAMITE DISPATCHES #20", "DYNAMITE ENTERTAINMENT", false)]
    [InlineData("DF BATMAN #1", "DC COMICS", false)] // only Dynamite's own DF listings
    [InlineData("DEFENDERS #1", "MARVEL COMICS", false)]
    public void SpotsDynamicForcesRows(string title, string publisher, bool expected) =>
        Assert.Equal(expected, LunarDistributionParser.IsDynamicForces(title, publisher));

    [Fact]
    public void RepairRemovesUnusedDfSeriesOnly()
    {
        var dir = Path.Combine(Path.GetTempPath(), "comicpos-test-" + Guid.NewGuid().ToString("N"));
        Environment.SetEnvironmentVariable("COMICPOS_DATA_DIR", dir);
        try
        {
            using (var db = new ComicDbContext())
            {
                db.Database.EnsureCreated();
                Series Make(string name, int stock) => new()
                {
                    Name = name, StartYear = 2026,
                    Issues = { new Issue { IssueNumber = 1, Publisher = "DYNAMITE ENTERTAINMENT", Covers = { new Cover { Barcode = name, CoverLetter = "A", StockQuantity = stock } } } },
                };
                db.AllSeries.AddRange(Make("DF BATMAN", 0), Make("DF VENOM", 2), Make("RED SONJA", 0));
                db.SaveChanges();
            }
            using (var db = new ComicDbContext())
                new AutoFetchService(db, new GcdService(), new StoreSettingsService(), new CustomerService(db)).RepairCatalogData(dryRun: false);
            using (var db = new ComicDbContext())
            {
                Assert.Equal(new[] { "DF VENOM", "RED SONJA" }, db.AllSeries.Select(s => s.Name).OrderBy(n => n).ToArray()); // stocked DF kept
                Assert.Equal(2, db.Issues.Count());
                Assert.Equal(2, db.Covers.Count());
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
