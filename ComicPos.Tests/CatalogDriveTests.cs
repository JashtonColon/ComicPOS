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
            // A fresh install's empty database, then "Load catalog from flash drive".
            using (var db = new ComicDbContext()) db.Database.EnsureCreated();
            Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
            Assert.Equal(2, CatalogDriveService.LoadFromDrive(drive).Copied);
            Assert.True(CatalogDriveService.SwapInLoadedCatalog()); // what startup does after the restart
            Assert.Single(Directory.GetFiles(store, "comic_pos.before-catalog-*.db")); // the empty one, moved aside
            using (var db = new ComicDbContext())
            {
                Assert.Equal(1, DataFolderMove.RebaseCoverPaths(db));
                Assert.Equal(1, DataFolderMove.RebaseFigurePaths(db));
            }
            using (var db = new ComicDbContext())
            {
                Assert.Equal((0, 0, 0, 0, 0), (db.Customers.Count(), db.Workers.Count(), db.Sales.Count(), db.SaleLines.Count(), db.PullListEntries.Count()));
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
                db.SaveChanges();
                // ...and a trigger that puts it back when workers are deleted.
                db.Database.ExecuteSqlRaw("CREATE TRIGGER keep AFTER DELETE ON Workers BEGIN INSERT INTO Workers (Name, Pin, IsActive) VALUES ('Intruder', '1234', 1); END");
            }
            Use(store); // releases the drive file before it's renamed
            File.Move(Path.Combine(drive, CatalogDriveService.FolderName, "comic_pos.db"), Path.Combine(drive, CatalogDriveService.FolderName, "catalog.db"));

            Directory.CreateDirectory(store);
            CatalogDriveService.LoadFromDrive(drive);
            CatalogDriveService.SwapInLoadedCatalog();
            using (var db = new ComicDbContext()) Assert.Equal(0, db.Workers.Count());
        }
        finally
        {
            Use(null!);
            foreach (var d in new[] { drive, store })
                try { Directory.Delete(d, true); } catch { }
        }
    }

    [Fact]
    public void NothingIsSwappedInWithoutALoadedCatalog()
    {
        var store = NewDir();
        Directory.CreateDirectory(store);
        try
        {
            Use(store);
            Assert.False(CatalogDriveService.SwapInLoadedCatalog());
            Assert.Throws<InvalidOperationException>(() => CatalogDriveService.LoadFromDrive(store));
        }
        finally
        {
            Use(null!);
            try { Directory.Delete(store, true); } catch { }
        }
    }
}
