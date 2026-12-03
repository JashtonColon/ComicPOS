using ComicPos.Core;
using ComicPos.Core.Models;
using ComicPos.Data;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace ComicPos.Tests;

public class IncentiveLabelTests
{
    [Theory]
    [InlineData("RI (15) Haines", "D", "Incentive 1:15")]
    [InlineData("INC 1:25 JAE LEE B&W VAR", "C", "Incentive 1:25")]
    [InlineData("RI", "E", "Incentive")]
    [InlineData("Haines", "D", "Cover D")]
    [InlineData("VINCENZO RICCARDI VAR", "B", "Cover B")] // "INC" inside a name is not an incentive
    [InlineData(null, "A", "Cover A (main)")]
    public void LabelsIncentivesByRatio(string? artist, string letter, string expected) =>
        Assert.Equal(expected, CoverLabel.Of(new Cover { CoverArtist = artist, CoverLetter = letter }));

    [Fact]
    public void IncentivesSortAfterRegularCovers()
    {
        var covers = new[]
        {
            new Cover { CoverLetter = "B", CoverArtist = "INC 1:50 X" },
            new Cover { CoverLetter = "D", CoverArtist = "RI (10) Y" },
            new Cover { CoverLetter = "C", CoverArtist = "Z" },
            new Cover { CoverLetter = "A" },
        };
        Assert.Equal(new[] { "A", "C", "D", "B" }, CoverLabel.Ordered(covers).Select(c => c.CoverLetter));
    }

    [Theory]
    [InlineData(null, "RI (15)", "RI (15)")]
    [InlineData("Haines", "RI (15)", "RI (15) Haines")]
    [InlineData("Tony Parker", "TONY PARKER", "Tony Parker")] // name already there: not doubled
    public void KeepsTheVariantNameInFrontOfTheArtist(string? artist, string name, string expected) =>
        Assert.Equal(expected, AutoFetchService.WithVariantName(artist, name));
}

[Collection("DataDir")]
public class RestoreIncentiveLabelTests
{
    [Fact]
    public void PutsTheRatioBackFromThePictureFileName()
    {
        var dir = Path.Combine(Path.GetTempPath(), "comicpos-test-" + Guid.NewGuid().ToString("N"));
        Environment.SetEnvironmentVariable("COMICPOS_DATA_DIR", dir);
        try
        {
            using (var db = new ComicDbContext())
            {
                db.Database.EnsureCreated();
                db.AllSeries.Add(new Series { Name = "Sonic the Hedgehog x Godzilla", StartYear = 2026, Issues = { new Issue { IssueNumber = 5, Covers =
                {
                    new Cover { Barcode = "82771403548300511", CoverLetter = "A", CoverImagePath = @"C:\x\Issue 005\Sonic the Hedgehog x Godzilla_5_A_prh-isbn.jpg" },
                    new Cover { Barcode = "82771403548300531", CoverLetter = "D", CoverArtist = "Haines", CoverImagePath = @"C:\x\Issue 005\Sonic the Hedgehog x Godzilla_5_RI (15)_prh-isbn.jpg" },
                } } } });
                db.SaveChanges();
            }
            using (var db = new ComicDbContext())
            {
                var settings = new StoreSettingsService();
                var svc = new AutoFetchService(db, new ComicVineService(settings), new ComicListService(), new ComicadeFocService(),
                    new GcdService(), new MetronService(settings), new LocgService(), settings, new CustomerService(db));
                svc.RepairCatalogData(dryRun: false);
            }
            using (var db = new ComicDbContext())
            {
                var covers = db.Covers.ToList();
                var ri = covers.Single(c => c.Barcode == "82771403548300531");
                Assert.Equal("RI (15) Haines", ri.CoverArtist);
                Assert.Equal("D", ri.CoverLetter); // letter kept - holds and stock use it
                Assert.Equal("Incentive 1:15", CoverLabel.Of(ri));
                Assert.Equal("Cover A (main)", CoverLabel.Of(covers.Single(c => c.Barcode == "82771403548300511")));
            }
        }
        finally
        {
            Environment.SetEnvironmentVariable("COMICPOS_DATA_DIR", null);
            Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
            try { Directory.Delete(dir, true); } catch { }
        }
    }

    [Fact]
    public void RemovesAGhostStandInButKeepsOneOnHold()
    {
        var dir = Path.Combine(Path.GetTempPath(), "comicpos-test-" + Guid.NewGuid().ToString("N"));
        Environment.SetEnvironmentVariable("COMICPOS_DATA_DIR", dir);
        try
        {
            using (var db = new ComicDbContext())
            {
                db.Database.EnsureCreated();
                var customer = new Customer { Name = "Pat" };
                var held = new Issue { IssueNumber = 6, Covers =
                {
                    new Cover { Barcode = "82771403548300611", CoverLetter = "A", Distributor = "PRH" },
                    new Cover { Barcode = "CLF-held", CoverLetter = "C" },
                } };
                db.AllSeries.Add(new Series { Name = "Sonic the Hedgehog x Godzilla", StartYear = 2026, Issues =
                {
                    new Issue { IssueNumber = 5, Covers =
                    {
                        new Cover { Barcode = "82771403548300511", CoverLetter = "A", Distributor = "PRH" },
                        new Cover { Barcode = "CLF-ghost", CoverLetter = "C" },
                    } },
                    held,
                } });
                db.IssueHolds.Add(new IssueHold { Customer = customer, Issue = held, CoverLetter = "C" });
                db.SaveChanges();
            }
            using (var db = new ComicDbContext())
            {
                var settings = new StoreSettingsService();
                var svc = new AutoFetchService(db, new ComicVineService(settings), new ComicListService(), new ComicadeFocService(),
                    new GcdService(), new MetronService(settings), new LocgService(), settings, new CustomerService(db));
                svc.RepairCatalogData(dryRun: false);
            }
            using (var db = new ComicDbContext())
            {
                var barcodes = db.Covers.Select(c => c.Barcode).ToList();
                Assert.DoesNotContain("CLF-ghost", barcodes);
                Assert.Contains("CLF-held", barcodes); // a customer is waiting on it
                Assert.Equal(4 - 1, barcodes.Count);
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
