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
    [InlineData("Rodriguez", "RI", "RI Rodriguez")] // "ri" inside a word isn't the label (2026-12-05: restored every run, never changed)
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
                var svc = new AutoFetchService(db, new GcdService(), settings, new CustomerService(db));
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

    // 2026-12-05: ComicList also made whole series of its own ("DETECTIVE COMICS #500"
    // for Lunar's "DETECTIVE COMICS (Facsimile Edition) #500"): 402 issues, all stand-ins,
    // no pictures, shown in New Books as blanks. Nothing will ever give them a cover.
    [Fact]
    public void RemovesASeriesMadeOnlyOfStandInsUnlessSomeoneSubscribes()
    {
        var dir = Path.Combine(Path.GetTempPath(), "comicpos-test-" + Guid.NewGuid().ToString("N"));
        Environment.SetEnvironmentVariable("COMICPOS_DATA_DIR", dir);
        try
        {
            using (var db = new ComicDbContext())
            {
                db.Database.EnsureCreated();
                db.AllSeries.Add(new Series { Name = "DETECTIVE COMICS (Facsimile Edition)", Issues =
                    { new Issue { IssueNumber = 500, Covers = { new Cover { Barcode = "76194139499200111", CoverLetter = "A", Distributor = "Lunar" } } } } });
                var blank = new Series { Name = "DETECTIVE COMICS", Issues =
                    { new Issue { IssueNumber = 500, Covers = { new Cover { Barcode = "CL-a", CoverLetter = "A" }, new Cover { Barcode = "CL-b", CoverLetter = "B" } } } } };
                db.AllSeries.Add(blank);
                // A stand-in trade linked to it (kept 6 blank series alive in the first try).
                db.SaveChanges();
                db.AllSeries.Add(new Series { Name = "DETECTIVE COMICS TP", CollectsSeriesId = blank.Id, Issues =
                    { new Issue { IssueNumber = 1, Type = IssueType.CollectedEdition, Covers = { new Cover { Barcode = "CLF-t", CoverLetter = "A" } } } } });
                var godzilla = new Series { Name = "Godzilla", Issues =
                    { new Issue { IssueNumber = 15, Covers = { new Cover { Barcode = "CL-g", CoverLetter = "A" } } } } };
                db.AllSeries.Add(godzilla);
                db.PullListEntries.Add(new PullListEntry { Customer = new Customer { Name = "Pat" }, Series = godzilla, PreferredCoverLetter = "A", IsActive = true });
                db.SaveChanges();
            }
            using (var db = new ComicDbContext())
                new AutoFetchService(db, new GcdService(), new StoreSettingsService(), new CustomerService(db)).RepairCatalogData(dryRun: false);
            using (var db = new ComicDbContext())
            {
                Assert.Equal(new[] { "76194139499200111", "CL-g" }, db.Covers.Select(c => c.Barcode).OrderBy(b => b).ToArray());
                Assert.Equal(new[] { "DETECTIVE COMICS (Facsimile Edition)", "Godzilla" }, db.AllSeries.Select(s => s.Name).OrderBy(n => n).ToArray());
                Assert.Equal(2, db.Issues.Count());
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
                var svc = new AutoFetchService(db, new GcdService(), settings, new CustomerService(db));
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

// 2026-12-04: a re-import filed PRH's "Hellboy in Love" paperback as cover B
// of comic #1 and re-marked the comic a collected edition.
[Collection("DataDir")]
public class TradeFiledAsComicCoverTests
{
    [Fact]
    public void RepairMovesTheTradeToItsOwnSeries()
    {
        var dir = Path.Combine(Path.GetTempPath(), "comicpos-test-" + Guid.NewGuid().ToString("N"));
        Environment.SetEnvironmentVariable("COMICPOS_DATA_DIR", dir);
        try
        {
            using (var db = new ComicDbContext())
            {
                db.Database.EnsureCreated();
                db.AllSeries.Add(new Series { Name = "Hellboy in Love", StartYear = 2022, Issues = { new Issue { IssueNumber = 1, Type = IssueType.CollectedEdition, Covers =
                {
                    new Cover { Barcode = "76156801018300111", CoverLetter = "A", Price = 3.99m },
                    new Cover { Barcode = "9781506733098", CoverLetter = "B", Price = 24.99m, Distributor = DistributorArchive.Prh, SourceRowKey = "9781506733098" },
                } } } });
                db.SaveChanges();
            }
            using (var db = new ComicDbContext())
                new AutoFetchService(db, new GcdService(), new StoreSettingsService(), new CustomerService(db)).RepairCatalogData(dryRun: false);
            using (var db = new ComicDbContext())
            {
                var comic = db.Issues.Include(i => i.Covers).Single(i => i.Series.Name == "Hellboy in Love");
                Assert.Equal(IssueType.SingleIssue, comic.Type);
                Assert.Equal("76156801018300111", comic.Covers.Single().Barcode);
                var trade = db.Issues.Include(i => i.Covers).Single(i => i.Series.Name == "Hellboy in Love TP");
                Assert.Equal((IssueType.CollectedEdition, "9781506733098", "A"), (trade.Type, trade.Covers.Single().Barcode, trade.Covers.Single().CoverLetter));
            }
        }
        finally
        {
            Environment.SetEnvironmentVariable("COMICPOS_DATA_DIR", null);
            Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
            try { Directory.Delete(dir, true); } catch { }
        }
    }

    // 2026-12-05: Titan's "Conan the Barbarian" #1 was PRH's 2023 L. Sprague de Camp
    // novel - imported before the comics, so the import's TP rule couldn't see them.
    [Fact]
    public void RepairMovesABookFiledAsItsOwnIssueToTheTradeSeries()
    {
        var dir = Path.Combine(Path.GetTempPath(), "comicpos-test-" + Guid.NewGuid().ToString("N"));
        Environment.SetEnvironmentVariable("COMICPOS_DATA_DIR", dir);
        try
        {
            using (var db = new ComicDbContext())
            {
                db.Database.EnsureCreated();
                db.AllSeries.Add(new Series { Name = "Conan the Barbarian", StartYear = 2026, Issues =
                {
                    new Issue { IssueNumber = 1, Type = IssueType.CollectedEdition, Covers =
                        { new Cover { Barcode = "9781803365251", CoverLetter = "A", Distributor = DistributorArchive.Prh } } },
                    new Issue { IssueNumber = 37, Covers = { new Cover { Barcode = "79361173649803711", CoverLetter = "A", Distributor = "Lunar" } } },
                } });
                db.SaveChanges();
            }
            using (var db = new ComicDbContext())
                new AutoFetchService(db, new GcdService(), new StoreSettingsService(), new CustomerService(db)).RepairCatalogData(dryRun: false);
            using (var db = new ComicDbContext())
            {
                Assert.Equal(new[] { 37f }, db.Issues.Where(i => i.Series.Name == "Conan the Barbarian").Select(i => i.IssueNumber).ToArray());
                var book = db.Covers.Include(c => c.Issue).ThenInclude(i => i.Series).Single(c => c.Barcode == "9781803365251");
                Assert.Equal(("Conan the Barbarian TP", IssueType.CollectedEdition), (book.Issue.Series.Name, book.Issue.Type));
            }
        }
        finally
        {
            Environment.SetEnvironmentVariable("COMICPOS_DATA_DIR", null);
            Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
            try { Directory.Delete(dir, true); } catch { }
        }
    }

    // 2026-12-20: PRH's Marvel variants were lettered in barcode order (X-Orcists
    // #1's "COVER B DIKE RUAN" showed as Cover E); the label's own letter wins.
    [Fact]
    public void CoversTakeTheLetterTheirLabelStates()
    {
        var dir = Path.Combine(Path.GetTempPath(), "comicpos-test-" + Guid.NewGuid().ToString("N"));
        Environment.SetEnvironmentVariable("COMICPOS_DATA_DIR", dir);
        try
        {
            using (var db = new ComicDbContext())
            {
                db.Database.EnsureCreated();
                var xorcists = new Issue { IssueNumber = 1, Covers =
                {
                    new Cover { Barcode = "75960621451800111", CoverLetter = "A", Distributor = "PRH" },
                    new Cover { Barcode = "75960621451800112", CoverLetter = "B", CoverArtist = "BEN HARVEY 2ND PRINTING VARIANT" },
                    new Cover { Barcode = "75960621451800116", CoverLetter = "C", CoverArtist = "COVER C NICK BRADSHAW 1:25" },
                    new Cover { Barcode = "75960621451800117", CoverLetter = "D", CoverArtist = "COVER F JENNY FRISON VIRGIN 1:100" },
                    new Cover { Barcode = "75960621451800121", CoverLetter = "E", CoverArtist = "COVER B DIKE RUAN" },
                    new Cover { Barcode = "75960621451800131", CoverLetter = "F", CoverArtist = "COVER D RUSSELL DAUTERMAN" },
                    new Cover { Barcode = "75960621451800141", CoverLetter = "G", CoverArtist = "COVER E JENNY FRISON" },
                    new Cover { Barcode = "75960621451800151", CoverLetter = "H", CoverArtist = "COVER G PEACH MOMOKO MOMO-TONE" },
                } };
                db.AllSeries.Add(new Series { Name = "X-Orcists", StartYear = 2026, Issues = { xorcists } });
                // No stated letters: left as they are.
                db.AllSeries.Add(new Series { Name = "Shaolin Cowboy", StartYear = 2026, Issues = { new Issue { IssueNumber = 3, Covers =
                {
                    new Cover { Barcode = "76156801595900311", CoverLetter = "A", Distributor = "PRH" },
                    new Cover { Barcode = "76156801595900321", CoverLetter = "B", CoverArtist = "(1:15) (James Stokoe)" },
                    new Cover { Barcode = "76156801595900331", CoverLetter = "C", CoverArtist = "(Gilbert Hernandez)" },
                } } } });
                // A store exclusive's own "Cover B" (another barcode run) and a label claiming A are not the book's letters.
                db.AllSeries.Add(new Series { Name = "Fight Girls", StartYear = 2026, Issues = { new Issue { IssueNumber = 1, Covers =
                {
                    new Cover { Barcode = "85001385402800111", CoverLetter = "A", CoverArtist = "Frank Cho" },
                    new Cover { Barcode = "85001385434900111", CoverLetter = "D", CoverArtist = "Frank Cho Bedrock City Comics Exclusive Cover B" },
                    new Cover { Barcode = "85001385402800121", CoverLetter = "B", CoverArtist = "Mike Deodato Cover A homage" },
                } } } });
                db.IssueHolds.Add(new IssueHold { Customer = new Customer { Name = "Pat" }, Issue = xorcists, CoverLetter = "E" });
                db.SaveChanges();
            }
            using (var db = new ComicDbContext())
                new AutoFetchService(db, new GcdService(), new StoreSettingsService(), new CustomerService(db)).RepairCatalogData(dryRun: false);
            using (var db = new ComicDbContext())
            {
                string Letter(string barcode) => db.Covers.Single(c => c.Barcode == barcode).CoverLetter;
                Assert.Equal("A", Letter("75960621451800111"));
                Assert.Equal("B", Letter("75960621451800121"));
                Assert.Equal("C", Letter("75960621451800116"));
                Assert.Equal("D", Letter("75960621451800131"));
                Assert.Equal("E", Letter("75960621451800141"));
                Assert.Equal("F", Letter("75960621451800117"));
                Assert.Equal("G", Letter("75960621451800151"));
                Assert.Equal("H", Letter("75960621451800112")); // the reprint moves out of B
                Assert.Equal("B", db.IssueHolds.Single().CoverLetter); // Pat's Dike Ruan cover
                Assert.Equal("B", Letter("76156801595900321"));
                Assert.Equal("C", Letter("76156801595900331"));
                Assert.Equal("D", Letter("85001385434900111"));
                Assert.Equal("B", Letter("85001385402800121"));
            }
        }
        finally
        {
            Environment.SetEnvironmentVariable("COMICPOS_DATA_DIR", null);
            Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
            try { Directory.Delete(dir, true); } catch { }
        }
    }

    // v1.0.23 moved Marvel incentives last by guess; with no letter stated anywhere
    // they go back to barcode order (what the import gave them), and holds follow.
    [Fact]
    public void GuessedIncentiveLettersGoBackToBarcodeOrder()
    {
        var dir = Path.Combine(Path.GetTempPath(), "comicpos-test-" + Guid.NewGuid().ToString("N"));
        Environment.SetEnvironmentVariable("COMICPOS_DATA_DIR", dir);
        try
        {
            using (var db = new ComicDbContext())
            {
                db.Database.EnsureCreated();
                var issue = new Issue { IssueNumber = 4, Covers =
                {
                    new Cover { Barcode = "75960621579900411", CoverLetter = "A", Distributor = "PRH" },
                    new Cover { Barcode = "75960621579900421", CoverLetter = "B", CoverArtist = "DAVID MARQUEZ" },
                    new Cover { Barcode = "75960621579900431", CoverLetter = "C", CoverArtist = "ATHILA FABBIO" },
                    new Cover { Barcode = "75960621579900416", CoverLetter = "D", CoverArtist = "CHRIS ALLEN 1:25" },
                } };
                db.AllSeries.Add(new Series { Name = "Spider-Man: Long Way Home", StartYear = 2026, Issues = { issue } });
                db.IssueHolds.Add(new IssueHold { Customer = new Customer { Name = "Pat" }, Issue = issue, CoverLetter = "B" });
                db.SaveChanges();
            }
            using (var db = new ComicDbContext())
                new AutoFetchService(db, new GcdService(), new StoreSettingsService(), new CustomerService(db)).RepairCatalogData(dryRun: false);
            using (var db = new ComicDbContext())
            {
                string Letter(string barcode) => db.Covers.Single(c => c.Barcode == barcode).CoverLetter;
                Assert.Equal("B", Letter("75960621579900416"));
                Assert.Equal("C", Letter("75960621579900421"));
                Assert.Equal("D", Letter("75960621579900431"));
                Assert.Equal("C", db.IssueHolds.Single().CoverLetter); // Pat's Marquez cover
            }
        }
        finally
        {
            Environment.SetEnvironmentVariable("COMICPOS_DATA_DIR", null);
            Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
            try { Directory.Delete(dir, true); } catch { }
        }
    }

    // 2026-12-20: Absolute Green Lantern #23 kept an old guessed date (#22's) while
    // Lunar's own row said a month later. Books not out yet take the newest
    // Lunar listing's dates; books already out are left alone.
    [Fact]
    public void UpcomingBooksTakeLunarsNewestDates()
    {
        var dir = Path.Combine(Path.GetTempPath(), "comicpos-test-" + Guid.NewGuid().ToString("N"));
        Environment.SetEnvironmentVariable("COMICPOS_DATA_DIR", dir);
        try
        {
            var today = DateOnly.FromDateTime(DateTime.Today);
            var guess = today.AddDays(30);
            DateOnly lunar = today.AddDays(58), lunarFoc = today.AddDays(33), past = today.AddDays(-14);
            var relative = Path.Combine("Sources", "Lunar", "test", "lunar_release_test.xlsx");
            var full = Path.Combine(dir, "DistributorArchive", relative);
            Directory.CreateDirectory(Path.GetDirectoryName(full)!);
            using (var wb = new ClosedXML.Excel.XLWorkbook())
            {
                var ws = wb.AddWorksheet("Sheet1");
                string[] head = { "ProductCode", "Title", "RetailCost", "Publisher", "FinalOrderCutoff", "InstoreDate", "UPC" };
                for (var c = 0; c < head.Length; c++) ws.Cell(1, c + 1).Value = head[c];
                void Row(int r, string title, DateOnly foc, DateOnly street, string upc)
                {
                    ws.Cell(r, 1).Value = $"T{r}"; ws.Cell(r, 2).Value = title; ws.Cell(r, 3).Value = "4.99"; ws.Cell(r, 4).Value = "DC Comics";
                    ws.Cell(r, 5).Value = foc.ToString("MM/dd/yyyy"); ws.Cell(r, 6).Value = street.ToString("MM/dd/yyyy"); ws.Cell(r, 7).Value = upc;
                }
                Row(2, "ABSOLUTE GREEN LANTERN #23 CVR A JAHNOY LINDSAY", lunarFoc, lunar, "76194138648502311");
                Row(3, "ABSOLUTE GREEN LANTERN #20 CVR A JAHNOY LINDSAY", lunarFoc, lunar, "76194138648502011");
                wb.SaveAs(full);
            }
            using (var db = new ComicDbContext())
            {
                db.Database.EnsureCreated();
                db.SourceFiles.Add(new SourceFile { Distributor = "Lunar", Kind = "release", Period = lunar.ToString("yyyy-MM-dd"),
                    RelativePath = relative, OriginalName = "lunar_release_test.xlsx", Sha256 = "test", DownloadedAt = DateTime.Now });
                db.AllSeries.Add(new Series { Name = "ABSOLUTE GREEN LANTERN", StartYear = 2025, Issues =
                {
                    new Issue { IssueNumber = 23, ReleaseDate = guess, FocDate = guess.AddDays(-21),
                        Covers = { new Cover { Barcode = "76194138648502311", CoverLetter = "A", Distributor = "Lunar" } } },
                    new Issue { IssueNumber = 20, ReleaseDate = past, FocDate = past.AddDays(-21),
                        Covers = { new Cover { Barcode = "76194138648502011", CoverLetter = "A", Distributor = "Lunar" } } },
                } });
                db.SaveChanges();
            }
            using (var db = new ComicDbContext())
                new AutoFetchService(db, new GcdService(), new StoreSettingsService(), new CustomerService(db)).RepairCatalogData(dryRun: false);
            using (var db = new ComicDbContext())
            {
                var upcoming = db.Issues.Single(i => i.IssueNumber == 23);
                Assert.Equal(lunar, upcoming.ReleaseDate);
                Assert.Equal(lunarFoc, upcoming.FocDate);
                Assert.Equal(past, db.Issues.Single(i => i.IssueNumber == 20).ReleaseDate); // already out: untouched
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
