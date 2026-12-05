using ComicPos.Core.Models;
using ComicPos.Data;
using ComicPos.Importers;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace ComicPos.Tests;

// 2026-12-05: Titan's "#17-20 PACK" bundles were read as issue #17 with a
// "20 PACK ..." artist - a fake Conan #17/#21/#25/#29/#33, and a $19.99 extra
// "cover" on #1 of 20 other series. A pack is its own product, like DC's
// "BUNDLES OF 25".
public class LunarPackTitleTests
{
    [Theory]
    [InlineData("CONAN THE BARBARIAN #17-20 PACK #5 ROBERTO DE LA TORRE PACK (MR)", "CONAN THE BARBARIAN #17-20 PACK", "#5 ROBERTO DE LA TORRE")]
    [InlineData("CONAN THE BARBARIAN #29- 32 PACK (MR)", "CONAN THE BARBARIAN #29-32 PACK", null)]
    [InlineData("LOOSE END #1-4 ROBERT HACK MOVIE HOMAGE PACK (MR)", "LOOSE END #1-4 PACK", "ROBERT HACK MOVIE HOMAGE")]
    public void ARangePackIsItsOwnProduct(string title, string series, string? variant)
    {
        var row = new LunarDistributionRow();
        LunarTitleParser.ApplyTitle(row, title);
        Assert.Equal(series, row.SeriesName);
        Assert.Equal(1f, row.IssueNumber);
        Assert.Equal(variant, row.VariantText);
    }

    [Fact]
    public void ANumberedStickerPackIsUnchanged()
    {
        var row = new LunarDistributionRow();
        LunarTitleParser.ApplyTitle(row, "ATA-BOY HORROR MOVIES 15 STICKER PACK # 2 (NET)");
        Assert.Equal("ATA-BOY HORROR MOVIES 15 STICKER PACK", row.SeriesName);
        Assert.Equal(2f, row.IssueNumber);
    }
}

[Collection("DataDir")]
public class PackRepairTests
{
    [Fact]
    public void PacksFiledAsAnIssueOrACoverMoveToTheirOwnSeries()
    {
        var dir = Path.Combine(Path.GetTempPath(), "comicpos-test-" + Guid.NewGuid().ToString("N"));
        Environment.SetEnvironmentVariable("COMICPOS_DATA_DIR", dir);
        try
        {
            static Cover Lunar(string barcode, string letter, string? artist) => new() { Barcode = barcode, CoverLetter = letter, CoverArtist = artist, Distributor = "Lunar" };
            using (var db = new ComicDbContext())
            {
                db.Database.EnsureCreated();
                // A fake Conan #17 series holding only the pack.
                db.AllSeries.Add(new Series { Name = "CONAN THE BARBARIAN", Issues =
                    { new Issue { IssueNumber = 17, Covers = { Lunar("79361173649800511", "A", "20 PACK #5 ROBERTO DE LA TORRE PACK (MR) Limited to 600 Copies") } } } });
                // A real #1 with the pack as an extra cover.
                db.AllSeries.Add(new Series { Name = "LOOSE END", Issues =
                    { new Issue { IssueNumber = 1, Covers = { Lunar("70985304048800111", "A", "ROBERT HACK"), Lunar("70985304048800711", "B", "4 ROBERT HACK MOVIE HOMAGE PACK (MR)") } } } });
                db.SaveChanges();
            }
            using (var db = new ComicDbContext())
                new AutoFetchService(db, new GcdService(), new StoreSettingsService(), new CustomerService(db)).RepairCatalogData(dryRun: false);
            using (var db = new ComicDbContext())
            {
                var names = db.AllSeries.Select(s => s.Name).OrderBy(n => n).ToArray();
                Assert.Equal(new[] { "CONAN THE BARBARIAN #17-20 PACK", "LOOSE END", "LOOSE END #1-4 PACK" }, names);
                var pack = db.Covers.Include(c => c.Issue).ThenInclude(i => i.Series).Single(c => c.Barcode == "70985304048800711");
                Assert.Equal(("LOOSE END #1-4 PACK", 1f, "A"), (pack.Issue.Series.Name, pack.Issue.IssueNumber, pack.CoverLetter));
                Assert.Equal("ROBERT HACK MOVIE HOMAGE", pack.CoverArtist);
                Assert.Equal(new[] { "70985304048800111" }, db.Covers.Where(c => c.Issue.Series.Name == "LOOSE END").Select(c => c.Barcode).ToArray());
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
