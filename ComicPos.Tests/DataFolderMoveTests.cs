using ComicPos.Core.Models;
using ComicPos.Data;
using Xunit;

namespace ComicPos.Tests;

[Collection("DataDir")]
public class DataFolderMoveTests
{
    [Fact]
    public void CoverPathsFromAnotherPcPointAtThisPcsCopy()
    {
        var dir = Path.Combine(Path.GetTempPath(), "comicpos-test-" + Guid.NewGuid().ToString("N"));
        Environment.SetEnvironmentVariable("COMICPOS_DATA_DIR", dir);
        try
        {
            const string oldRoot = @"C:\Users\OldRegister\AppData\Local\ComicPos\";
            Directory.CreateDirectory(Path.Combine(dir, "CoverImages"));
            File.WriteAllText(Path.Combine(dir, "CoverImages", "a.jpg"), "x");
            using (var db = new ComicDbContext())
            {
                db.Database.EnsureCreated();
                db.AllSeries.Add(new Series { Name = "X", StartYear = 2026, Issues = { new Issue { IssueNumber = 1, Covers =
                {
                    new Cover { Barcode = "1", CoverLetter = "A", CoverImagePath = oldRoot + @"CoverImages\a.jpg", HiResImagePath = oldRoot + @"CoverImages\a.jpg" },
                    new Cover { Barcode = "2", CoverLetter = "B" },
                } } } });
                db.SaveChanges();
            }
            using (var db = new ComicDbContext())
            {
                Assert.Equal(1, DataFolderMove.RebaseCoverPaths(db));
                Assert.Equal(0, DataFolderMove.RebaseCoverPaths(db)); // second start: nothing left to do
            }
            using (var db = new ComicDbContext())
            {
                var c = db.Covers.Single(x => x.Barcode == "1");
                Assert.True(File.Exists(c.CoverImagePath));
                Assert.Equal(c.CoverImagePath, c.HiResImagePath);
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
