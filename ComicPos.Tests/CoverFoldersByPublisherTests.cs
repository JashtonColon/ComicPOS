using ComicPos.Core.Models;
using ComicPos.Data;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace ComicPos.Tests;

// 2026-12-04: 20k series folders side by side -> Series\<Publisher>\<Series>.
[Collection("DataDir")]
public class CoverFoldersByPublisherTests
{
    [Fact]
    public void MovesOldFoldersUnderTheirPublisherAndKeepsCoversPointingAtThem()
    {
        var dir = Path.Combine(Path.GetTempPath(), "comicpos-test-" + Guid.NewGuid().ToString("N"));
        Environment.SetEnvironmentVariable("COMICPOS_DATA_DIR", dir);
        try
        {
            var root = Path.Combine(dir, "DistributorArchive", "Series");
            int batmanId;
            using (var db = new ComicDbContext())
            {
                db.Database.EnsureCreated();
                var batman = new Series { Name = "BATMAN", StartYear = 2025, Issues = { new Issue { IssueNumber = 1, Publisher = "DC COMICS" } } };
                db.AllSeries.Add(batman);
                db.SaveChanges();
                batmanId = batman.Id;
                var old = Path.Combine(root, $"BATMAN [{batmanId}]", "Issues", "Issue 001");
                Directory.CreateDirectory(old);
                File.WriteAllText(Path.Combine(old, "A.jpg"), "x");
                batman.Issues[0].Covers.Add(new Cover { Barcode = "1", CoverLetter = "A", CoverImagePath = Path.Combine(old, "A.jpg"),
                    HiResImagePath = Path.Combine("Series", $"BATMAN [{batmanId}]", "Issues", "Issue 001", "A_hires.jpg") });
                db.SaveChanges();
            }
            using (var db = new ComicDbContext())
                Assert.Equal(1, new AutoFetchService(db, new GcdService(), new StoreSettingsService(), new CustomerService(db)).FileSeriesFoldersByPublisher(default));

            var now = Path.Combine(root, "DC", $"BATMAN [{batmanId}]", "Issues", "Issue 001");
            using (var db = new ComicDbContext())
            {
                var c = db.Covers.Single();
                Assert.Equal(Path.Combine(now, "A.jpg"), c.CoverImagePath);
                Assert.True(File.Exists(c.CoverImagePath));
                Assert.Equal(Path.Combine("Series", "DC", $"BATMAN [{batmanId}]", "Issues", "Issue 001", "A_hires.jpg"), c.HiResImagePath);

                // A new series goes straight into its publisher's folder; an old one is found where it is.
                var archive = new DistributorArchive(db, new StoreSettingsService());
                var spawn = new Series { Id = 999, Name = "SPAWN", Issues = { new Issue { Publisher = "IMAGE COMICS" } } };
                Assert.Equal(Path.Combine(root, "Image", "SPAWN [999]"), archive.SeriesFolder(spawn));
                Assert.Equal(Path.Combine(root, "DC", $"BATMAN [{batmanId}]"), archive.SeriesFolder(db.AllSeries.Include(s => s.Issues).Single()));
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
