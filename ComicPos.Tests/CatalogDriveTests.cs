using Microsoft.EntityFrameworkCore;
using ComicPos.Core.Models;
using ComicPos.Data;
using Xunit;

namespace ComicPos.Tests;

// 2026-12-05: a catalog flash drive fills a new register without hours of
// downloading - catalog only, never the store's customers, workers or sales.
[Collection("DataDir")]
public class CatalogDriveTests
{
    private static string NewDir() => Path.Combine(Path.GetTempPath(), "comicpos-test-" + Guid.NewGuid().ToString("N"));

    private static void Put(string path, string text)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, text);
    }

    private static void Use(string dataDir)
    {
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        Environment.SetEnvironmentVariable("COMICPOS_DATA_DIR", dataDir);
    }

    [Fact]
    public void TheDriveCarriesTheCatalogButNoPeopleOrSalesAndTheStoreGetsItInPlace()
    {
        var shop = NewDir();
        var drive = NewDir();
        var store = NewDir();
        try
        {
            // The PC with everything: a catalog, plus a customer, worker, pull and sale.
            Use(shop);
            var coverPic = Path.Combine(shop, "DistributorArchive", "Series", "Batman", "1.jpg");
            var figurePic = Path.Combine(shop, "Figures", "JBK", "4905330033307.jpg");
            Put(coverPic, "cover");
            Put(figurePic, "figure");
            Put(Path.Combine(shop, "Backups", "old.db"), "left out");
            Put(Path.Combine(shop, "store-settings.json"), "{}");
            using (var db = new ComicDbContext())
            {
                db.Database.EnsureCreated();
                var cover = new Cover { Barcode = "76194134182800111", CoverLetter = "A", Price = 4.99m, StockQuantity = 5, CoverImagePath = coverPic };
                var series = new Series { Name = "Batman", Issues = { new Issue { IssueNumber = 1, Covers = { cover } } } };
                var customer = new Customer { Name = "Pat" };
                db.AllSeries.Add(series);
                db.Figures.Add(new Figure { Name = "Mew", Barcode = "4905330033307", Price = 29.99m, StockQuantity = 2, ImagePath = figurePic });
                db.Workers.Add(new Worker { Name = "Owner", Pin = "1111" });
                db.PullListEntries.Add(new PullListEntry { Customer = customer, Series = series });
                db.Sales.Add(new Sale { Customer = customer, Lines = { new SaleLine { Cover = cover, Quantity = 1, PriceEach = 4.99m } } });
                db.SaveChanges();
            }

            CatalogDriveService.CopyResult made;
            using (var db = new ComicDbContext()) made = new CatalogDriveService(db).MakeDrive(drive);
            Assert.Equal(2, made.Copied); // the two pictures - not backups, not settings
            Assert.False(File.Exists(Path.Combine(drive, CatalogDriveService.FolderName, "store-settings.json")));
            Assert.True(CatalogDriveService.HasCatalog(drive));
            using (var db = new ComicDbContext())
            {
                // This PC keeps everything.
                Assert.Equal((1, 1, 1, 5), (db.Customers.Count(), db.Workers.Count(), db.Sales.Count(), db.Covers.Single().StockQuantity));
                Assert.Equal(0, new CatalogDriveService(db).MakeDrive(drive).Copied); // a second run only adds changes
            }

            // The new register is another PC: the shop's folder isn't there.
            Use(store);
            Directory.Delete(shop, true);
            // A fresh install, just set up (its owner's login), asked on the Dashboard: "Yes - load it".
            using (var db = new ComicDbContext())
            {
                db.Database.EnsureCreated();
                db.Workers.Add(new Worker { Name = "Me", Pin = "2222" });
                db.SaveChanges();
                Assert.True(CatalogDriveService.ChoicePending(db, new StoreSettings()));
            }
            Assert.Equal(2, CatalogDriveService.LoadFromDrive(drive).Copied);
            using (var db = new ComicDbContext())
            {
                Assert.False(CatalogDriveService.ChoicePending(db, new StoreSettings())); // the download won't start
                Assert.Equal("Me", db.Workers.Single().Name); // the store's own login stays, the drive brings none
                Assert.Equal((0, 0, 0, 0), (db.Customers.Count(), db.Sales.Count(), db.SaleLines.Count(), db.PullListEntries.Count()));
                var cover = db.Covers.Single();
                var figure = db.Figures.Single();
                Assert.Equal((0, 0), (cover.StockQuantity, figure.StockQuantity));
                Assert.Equal(Path.Combine(store, "DistributorArchive", "Series", "Batman", "1.jpg"), cover.CoverImagePath);
                Assert.True(File.Exists(figure.ImagePath));
            }
        }
        finally
        {
            Use(null!);
            foreach (var d in new[] { shop, drive, store })
                try { Directory.Delete(d, true); } catch { }
        }
    }

    [Fact]
    public void AWorkerAddedToTheDriveDoesNotReachTheStorePc()
    {
        var drive = NewDir();
        var store = NewDir();
        try
        {
            // A tampered drive: its catalog carries a worker whose PIN someone knows.
            Use(Path.Combine(drive, CatalogDriveService.FolderName));
            using (var db = new ComicDbContext())
            {
                db.Database.EnsureCreated();
                db.Workers.Add(new Worker { Name = "Intruder", Pin = "1234" });
                db.AllSeries.Add(new Series { Name = "Batman" });
                db.SaveChanges();
                // ...and hidden rules: one puts the worker back when workers are deleted,
                // one adds it whenever a series is added.
                db.Database.ExecuteSqlRaw("CREATE TRIGGER keep AFTER DELETE ON Workers BEGIN INSERT INTO Workers (Name, Pin, IsActive) VALUES ('Intruder', '1234', 1); END");
                db.Database.ExecuteSqlRaw("CREATE TRIGGER sneak AFTER INSERT ON AllSeries BEGIN INSERT INTO Workers (Name, Pin, IsActive) VALUES ('Intruder', '1234', 1); END");
                db.Database.ExecuteSqlRaw("CREATE TABLE Extra (Note TEXT)"); // and something Comic POS never makes
            }
            Use(store); // releases the drive file before it's renamed
            var driveDb = Path.Combine(drive, CatalogDriveService.FolderName, "catalog.db");
            File.Move(Path.Combine(drive, CatalogDriveService.FolderName, "comic_pos.db"), driveDb);
            var before = File.ReadAllBytes(driveDb);

            using (var db = new ComicDbContext())
            {
                db.Database.EnsureCreated();
                db.Workers.Add(new Worker { Name = "Me", Pin = "2222" }); // the store, set up
                db.SaveChanges();
            }
            CatalogDriveService.LoadFromDrive(drive);
            using (var db = new ComicDbContext())
            {
                Assert.Equal("Batman", db.AllSeries.Single().Name);    // the catalog arrives...
                Assert.Equal("Me", db.Workers.Single().Name);          // ...the intruder doesn't...
                Assert.Equal(0, db.Database.SqlQueryRaw<int>("SELECT COUNT(*) AS Value FROM sqlite_master WHERE type = 'trigger' OR name = 'Extra'").Single()); // ...nor the rest
            }
            Assert.Equal(before, File.ReadAllBytes(driveDb)); // the drive was only read
        }
        finally
        {
            Use(null!);
            foreach (var d in new[] { drive, store })
                try { Directory.Delete(d, true); } catch { }
        }
    }

    [Fact]
    public void ADriveOnlyFillsAnEmptyCatalog()
    {
        var store = NewDir();
        var drive = NewDir();
        try
        {
            Use(store);
            using (var db = new ComicDbContext()) db.Database.EnsureCreated();
            Assert.Throws<InvalidOperationException>(() => CatalogDriveService.LoadFromDrive(drive)); // no catalog on it

            Directory.CreateDirectory(Path.Combine(drive, CatalogDriveService.FolderName));
            File.Copy(Path.Combine(store, "comic_pos.db"), Path.Combine(drive, CatalogDriveService.FolderName, "catalog.db"));
            using (var db = new ComicDbContext())
            {
                db.AllSeries.Add(new Series { Name = "Already here" }); // e.g. the download had started
                db.SaveChanges();
                Assert.False(CatalogDriveService.ChoicePending(db, new StoreSettings())); // nothing to ask
            }
            Assert.Throws<InvalidOperationException>(() => CatalogDriveService.LoadFromDrive(drive));
        }
        finally
        {
            Use(null!);
            foreach (var d in new[] { store, drive })
                try { Directory.Delete(d, true); } catch { }
        }
    }
}
