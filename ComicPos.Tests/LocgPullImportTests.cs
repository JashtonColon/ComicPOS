using ComicPos.Core.Models;
using ComicPos.Data;
using ComicPos.Importers;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace ComicPos.Tests;

// The LOCG Subscriptions import is meant to be re-run weekly, so the rules
// that matter: a preview writes nothing, a second run adds nothing, and an
// existing entry's chosen cover isn't reset.
[Collection("DataDir")]
public class LocgPullImportTests
{
    [Fact]
    public void ImportMatchesSeriesAndCanBeRepeated()
    {
        var dir = Path.Combine(Path.GetTempPath(), "comicpos-test-" + Guid.NewGuid().ToString("N"));
        Environment.SetEnvironmentVariable("COMICPOS_DATA_DIR", dir);
        try
        {
            using (var db = new ComicDbContext())
            {
                db.Database.EnsureCreated();
                var old = new Series { Name = "Nightwing", StartYear = 1996, Issues = { new Issue { IssueNumber = 1, ReleaseDate = new DateOnly(1996, 1, 1) } } };
                var current = new Series { Name = "Nightwing", StartYear = 1997, Issues = { new Issue { IssueNumber = 130, ReleaseDate = new DateOnly(2026, 11, 25) } } };
                var batman = new Series { Name = "Absolute Batman", StartYear = 2024 };
                var mmpr = new Series { Name = "Mighty Morphin Power Rangers (2026)", StartYear = 2026 };
                var ann = new Customer { Name = "Ann" };
                db.AllSeries.AddRange(old, current, batman, mmpr);
                db.Customers.Add(ann);
                db.PullListEntries.Add(new PullListEntry { Customer = ann, Series = batman, PreferredCoverLetter = "B" });
                db.SaveChanges();
            }

            var rows = new List<LocgSubscriptionRow>
            {
                new("Absolute Batman", 2024, "DC Comics", "ann", true, 1),   // already on Ann's list (name case differs)
                new("Nightwing", 2016, "DC Comics", "Ann", true, 2),          // year differs: newest volume wins and takes LOCG's year
                new("Mighty Morphin Power Rangers", 2026, "BOOM!", "Ann", true, 1), // the POS name carries "(2026)"
                new("Firefly", 2027, "BOOM!", "Smith, Bo", true, 1),                 // not in the catalog yet
                new("Absolute Batman", 2024, "DC Comics", "Smith, Bo", true, 1), // new customer, LOCG "Last, First"
                new("Absolute Batman", 2024, "DC Comics", "Cy", false, 1),    // inactive on LOCG
                new("Absolute Batman", 2099, "DC Comics", "Ann", true, 1),    // announced relaunch: waits, not the 2024 volume
            };

            using (var db = new ComicDbContext())
            {
                var preview = new LocgPullImportService(db).Import(rows, dryRun: true);
                Assert.Equal((3, 1, 1, 1), (preview.EntriesAdded, preview.AlreadyOnList, preview.CustomersCreated, preview.Inactive));
                Assert.Equal(new[] { "Absolute Batman (2099)", "Firefly (2027)" }, preview.Unmatched);
                Assert.Equal(new[] { "Nightwing (1997) → (2016)" }, preview.NameOnlyMatches);
            }
            using (var db = new ComicDbContext())
            {
                Assert.Equal(1, db.PullListEntries.Count()); // preview wrote nothing
                Assert.Equal(1997, db.AllSeries.Single(s => s.Name == "Nightwing" && s.StartYear > 1996).StartYear);
            }

            using (var db = new ComicDbContext())
                Assert.Equal(3, new LocgPullImportService(db).Import(rows, dryRun: false).EntriesAdded);
            using (var db = new ComicDbContext())
                Assert.Equal(0, new LocgPullImportService(db).Import(rows, dryRun: false).EntriesAdded);

            using (var db = new ComicDbContext())
            {
                Assert.Equal(4, db.PullListEntries.Count());
                Assert.Equal(2, db.Customers.Count());
                Assert.Contains(db.Customers, c => c.Name == "Bo Smith");
                Assert.Equal("B", db.PullListEntries.Single(e => e.Customer.Name == "Ann" && e.Series.Name == "Absolute Batman").PreferredCoverLetter);
                var nw = db.PullListEntries.Include(e => e.Series).Single(e => e.Series.Name == "Nightwing");
                Assert.Equal((2016, 2, true), (nw.Series.StartYear, nw.Quantity, nw.Series.StartYearFromLocg));
            }

            // Firefly gets solicited: the hourly ResolveWaiting adds it; the relaunch keeps waiting.
            Assert.Equal(2, LocgPullImportService.LoadWaiting().Count);
            using (var db = new ComicDbContext())
            {
                db.AllSeries.Add(new Series { Name = "FIREFLY", StartYear = 2027 });
                db.SaveChanges();
            }
            using (var db = new ComicDbContext())
                Assert.Equal(1, new LocgPullImportService(db).ResolveWaiting()!.EntriesAdded);
            Assert.Equal("Absolute Batman", LocgPullImportService.LoadWaiting().Single().SeriesName);
        }
        finally
        {
            Environment.SetEnvironmentVariable("COMICPOS_DATA_DIR", null);
            Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
            try { Directory.Delete(dir, true); } catch (IOException) { }
        }
    }

    // The drop folder: a Subscriptions export is imported and filed under
    // "Imported"; anything else is set aside under "Not imported" with the reason.
    [Fact]
    public void FolderImportFilesEachDownloadAway()
    {
        var dir = Path.Combine(Path.GetTempPath(), "comicpos-test-" + Guid.NewGuid().ToString("N"));
        Environment.SetEnvironmentVariable("COMICPOS_DATA_DIR", dir);
        try
        {
            using (var db = new ComicDbContext())
            {
                db.Database.EnsureCreated();
                db.AllSeries.Add(new Series { Name = "Absolute Batman", StartYear = 2024 });
                db.SaveChanges();
            }
            var folder = LocgPullImportService.DefaultImportFolder;
            Directory.CreateDirectory(folder);
            using (var wb = new ClosedXML.Excel.XLWorkbook())
            {
                var ws = wb.AddWorksheet("Subscriptions");
                ws.Cell(1, 1).Value = "Series"; ws.Cell(1, 2).Value = "Customer"; ws.Cell(1, 3).Value = "Subscription Status";
                ws.Cell(2, 1).Value = "Absolute Batman (2024 - Present)"; ws.Cell(2, 2).Value = "Smith, Bo"; ws.Cell(2, 3).Value = "Active";
                wb.SaveAs(Path.Combine(folder, "Subscriptions-ComicGeeks.xlsx"));
            }
            File.WriteAllText(Path.Combine(folder, "Pulls-ComicGeeks.xls"), "not a spreadsheet");
            foreach (var f in Directory.GetFiles(folder)) File.SetLastWriteTimeUtc(f, DateTime.UtcNow.AddMinutes(-1)); // done downloading

            var settings = new StoreSettingsService();
            using (var db = new ComicDbContext())
                new LocgPullImportService(db).ImportFromFolder(settings);

            Assert.Empty(Directory.GetFiles(folder));
            Assert.Single(Directory.GetFiles(Path.Combine(folder, "Imported")));
            Assert.Single(Directory.GetFiles(Path.Combine(folder, "Not imported")));
            Assert.NotNull(settings.Load().LastLocgImportAt);
            using (var db = new ComicDbContext())
                Assert.Equal("Bo Smith", db.PullListEntries.Include(e => e.Customer).Single().Customer.Name);
        }
        finally
        {
            Environment.SetEnvironmentVariable("COMICPOS_DATA_DIR", null);
            Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
            try { Directory.Delete(dir, true); } catch (IOException) { }
        }
    }
}
