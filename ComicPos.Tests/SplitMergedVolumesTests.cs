using ComicPos.Core.Models;
using ComicPos.Data;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace ComicPos.Tests;

// 2026-12-05: BATMAN (2025) held later printings of the 2016 run's #89/#90/#104.
// Step 5 said it moved them to the 2016 series, but that series already had those
// numbers, so it skipped them - and the stray 2020 dates linked the 2020 trades to
// the 2025 run.
[Collection("DataDir")]
public class SplitMergedVolumesTests
{
    [Fact]
    public void LaterPrintingsJoinTheOldRunsIssueWhenItAlreadyHasThatNumber()
    {
        var dir = Path.Combine(Path.GetTempPath(), "comicpos-test-" + Guid.NewGuid().ToString("N"));
        Environment.SetEnvironmentVariable("COMICPOS_DATA_DIR", dir);
        try
        {
            const string oldUpc = "761941341828", newUpc = "761941391632";
            static Issue Issue(int n, string date, params string[] barcodes) => new()
            {
                IssueNumber = n, Publisher = "DC COMICS", ReleaseDate = DateOnly.Parse(date),
                Covers = barcodes.Select((b, i) => new Cover { Barcode = b, CoverLetter = ((char)('A' + i)).ToString(), Distributor = "Lunar" }).ToList(),
            };
            int oldId, newId;
            using (var db = new ComicDbContext())
            {
                db.Database.EnsureCreated();
                var old = new Series { Name = "BATMAN", StartYear = 2016, Issues =
                {
                    Issue(89, "2020-02-19", oldUpc + "08911", oldUpc + "08921"),
                    Issue(90, "2020-03-04", oldUpc + "09011"),
                    Issue(104, "2020-12-01", oldUpc + "10411"),
                } };
                var current = new Series { Name = "BATMAN", StartYear = 2025, Issues =
                {
                    Issue(1, "2025-09-03", newUpc + "00111"),
                    Issue(2, "2025-10-01", newUpc + "00211"),
                    Issue(3, "2025-11-05", newUpc + "00311"),
                    Issue(89, "2020-04-28", oldUpc + "08913"),  // 3rd printing
                    Issue(90, "2020-09-08", oldUpc + "09013"),
                    Issue(104, "2020-12-02", oldUpc + "10441"),
                    Issue(428, "2023-12-12", "76194138384200111"), // "Robin Lives!" one-shot: stays, but isn't the run's start
                } };
                // A poster insert sold with the old run's #125, under its own UPC.
                var insert = new Series { Name = "BATMAN", Issues = { Issue(125, "2022-05-31", "76194137763600111") } };
                old.Issues.Add(Issue(125, "2022-07-05", oldUpc + "12511"));
                db.AllSeries.AddRange(old, current, insert);
                db.SaveChanges();
                oldId = old.Id; newId = current.Id;
                db.AllSeries.Add(new Series { Name = "BATMAN (2020) TP VOL 01 THEIR DARK DESIGNS", Issues =
                    { new Issue { IssueNumber = 1, Type = IssueType.CollectedEdition, Publisher = "DC COMICS", ReleaseDate = new DateOnly(2021, 11, 2),
                                  Covers = { new Cover { Barcode = "9781779512345", CoverLetter = "A" } } } } });
                db.AllSeries.Add(new Series { Name = "BATMAN (2022) TP VOL 04 DARK PRISONS", Issues =
                    { new Issue { IssueNumber = 1, Type = IssueType.CollectedEdition, Publisher = "DC COMICS", ReleaseDate = new DateOnly(2025, 3, 4),
                                  Covers = { new Cover { Barcode = "9781779599999", CoverLetter = "A" } } } } });
                db.SaveChanges();
            }
            using (var db = new ComicDbContext())
                new AutoFetchService(db, new GcdService(), new StoreSettingsService(), new CustomerService(db)).RepairCatalogData(dryRun: false);
            using (var db = new ComicDbContext())
            {
                var current = db.Issues.Where(i => i.SeriesId == newId).Select(i => i.IssueNumber).OrderBy(n => n).ToList();
                Assert.Equal(new[] { 1f, 2f, 3f, 428f }, current);
                Assert.Equal(2, db.Covers.Count(c => c.Issue.SeriesId == oldId && c.Issue.IssueNumber == 125));
                Assert.Equal(2, db.AllSeries.Count(s => s.Name == "BATMAN")); // the insert's emptied series is gone
                var old89 = db.Issues.Include(i => i.Covers).Single(i => i.SeriesId == oldId && i.IssueNumber == 89);
                Assert.Equal(new[] { oldUpc + "08911", oldUpc + "08913", oldUpc + "08921" }, old89.Covers.Select(c => c.Barcode).OrderBy(b => b).ToArray());
                Assert.Equal(3, old89.Covers.Select(c => c.CoverLetter).Distinct().Count());
                Assert.Equal(oldId, db.AllSeries.Single(s => s.Name.StartsWith("BATMAN (2020)")).CollectsSeriesId);
                Assert.Equal(oldId, db.AllSeries.Single(s => s.Name.StartsWith("BATMAN (2022)")).CollectsSeriesId);
            }
        }
        finally
        {
            Environment.SetEnvironmentVariable("COMICPOS_DATA_DIR", null);
            Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
            try { Directory.Delete(dir, true); } catch { }
        }
    }

    // 2026-12-05: PRH's "Tides of the Tyrant-king" and Lunar's "TYRANT KING" made two
    // series of one run (#2-3 and #1, #4): the name key kept the hyphen.
    [Fact]
    public void TwoSpellingsOfOneRunBecomeOneSeries()
    {
        var dir = Path.Combine(Path.GetTempPath(), "comicpos-test-" + Guid.NewGuid().ToString("N"));
        Environment.SetEnvironmentVariable("COMICPOS_DATA_DIR", dir);
        try
        {
            const string upc = "659460006031";
            static Issue Issue(int n, string barcode) => new() { IssueNumber = n, Publisher = "TITAN", Covers = { new Cover { Barcode = barcode, CoverLetter = "A", Distributor = "Lunar" } } };
            int keepId;
            using (var db = new ComicDbContext())
            {
                db.Database.EnsureCreated();
                var prh = new Series { Name = "Conan the Barbarian: Tides of the Tyrant-king", Issues = { Issue(2, upc + "00211"), Issue(3, upc + "00311") } };
                var lunar = new Series { Name = "CONAN THE BARBARIAN TIDES OF THE TYRANT KING", Issues = { Issue(1, upc + "00111"), Issue(4, upc + "00411") } };
                // Another volume under the other spelling: a different UPC, stays apart.
                var older = new Series { Name = "Conan the Barbarian: Tides of the Tyrant King", Issues = { Issue(1, "65946000999900111") } };
                db.AllSeries.AddRange(prh, lunar, older);
                db.PullListEntries.Add(new PullListEntry { Customer = new Customer { Name = "Pat" }, Series = lunar, PreferredCoverLetter = "A", IsActive = true });
                db.SaveChanges();
                keepId = prh.Id;
            }
            using (var db = new ComicDbContext())
                new AutoFetchService(db, new GcdService(), new StoreSettingsService(), new CustomerService(db)).RepairCatalogData(dryRun: false);
            using (var db = new ComicDbContext())
            {
                Assert.Equal(new[] { 1f, 2f, 3f, 4f }, db.Issues.Where(i => i.SeriesId == keepId).Select(i => i.IssueNumber).OrderBy(n => n).ToArray());
                Assert.Equal(2, db.AllSeries.Count());
                Assert.Equal(keepId, db.PullListEntries.Single().SeriesId);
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
