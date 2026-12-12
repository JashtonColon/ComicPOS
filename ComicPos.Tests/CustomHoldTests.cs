using ComicPos.Core.Models;
using ComicPos.Data;
using Xunit;

namespace ComicPos.Tests;

// 2026-12-12: a hold on anything typed in, with no catalog book behind it.
[Collection("DataDir")]
public class CustomHoldTests
{
    [Fact]
    public void ACustomHoldIsListedSearchableAndNeverOnTheShelf()
    {
        var dir = Path.Combine(Path.GetTempPath(), "comicpos-test-" + Guid.NewGuid().ToString("N"));
        Environment.SetEnvironmentVariable("COMICPOS_DATA_DIR", dir);
        try
        {
            int customerId;
            using (var db = new ComicDbContext())
            {
                db.Database.EnsureCreated();
                var c = new Customer { Name = "Devon" };
                db.Customers.Add(c);
                db.SaveChanges();
                customerId = c.Id;
            }
            using (var db = new ComicDbContext())
            {
                var holds = new IssueHoldService(db);
                holds.CreateCustomHold(customerId, "  Batman statue ", 1, "call when in");
                Assert.Throws<ArgumentException>(() => holds.CreateCustomHold(customerId, " "));

                var h = Assert.Single(holds.GetAllOutstanding());
                Assert.Null(h.Issue);
                Assert.Equal("Batman statue", h.Item);
                Assert.Empty(holds.ShelfCopiesFor(new[] { h }));
                Assert.True(IssueHoldService.MatchesSearch(h, "statue"));
                Assert.False(IssueHoldService.MatchesSearch(h, "spawn"));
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
