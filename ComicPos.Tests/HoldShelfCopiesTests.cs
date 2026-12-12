using ComicPos.Core.Models;
using ComicPos.Data;
using Xunit;

namespace ComicPos.Tests;

// Who the copies on the shelf really belong to (2026-12-11): pull boxes first,
// then holds oldest first, so two holds can't both read "In the store".
[Collection("DataDir")]
public class HoldShelfCopiesTests
{
    [Fact]
    public void PullSubscribersThenOlderHoldsGetTheCopiesFirst()
    {
        var dir = Path.Combine(Path.GetTempPath(), "comicpos-test-" + Guid.NewGuid().ToString("N"));
        Environment.SetEnvironmentVariable("COMICPOS_DATA_DIR", dir);
        try
        {
            using var db = new ComicDbContext();
            db.Database.EnsureCreated();
            var series = new Series { Name = "BATMAN" };
            var issue = new Issue { IssueNumber = 1, Series = series, ReleaseDate = DateOnly.FromDateTime(DateTime.Today) };
            var coverA = new Cover { Barcode = "1", CoverLetter = "A", StockQuantity = 2, Issue = issue };
            db.Covers.AddRange(coverA, new Cover { Barcode = "2", CoverLetter = "B", StockQuantity = 5, Issue = issue });
            var puller = new Customer { Name = "Puller" };
            var first = new Customer { Name = "First" };
            var second = new Customer { Name = "Second" };
            db.Customers.AddRange(puller, first, second);
            db.PullListEntries.Add(new PullListEntry { Customer = puller, Series = series, PreferredCoverLetter = "A" });
            db.SaveChanges();

            var holds = new IssueHoldService(db);
            var h1 = holds.CreateHold(first.Id, issue.Id, "A");
            var h2 = holds.CreateHold(second.Id, issue.Id, "a");
            h2.CreatedAt = h1.CreatedAt.AddMinutes(1);
            db.SaveChanges();

            // 2 copies: 1 to the pull box, 1 to the older hold, none left for the newer one.
            var shelf = holds.ShelfCopiesFor(holds.GetAllOutstanding());
            Assert.Equal(1, shelf[h1.Id]);
            Assert.Equal(0, shelf[h2.Id]);

            // The subscriber buys theirs: stock drops to 1 and their claim ends - same answer.
            db.Sales.Add(new Sale { CustomerId = puller.Id, Lines = { new SaleLine { CoverId = coverA.Id, Quantity = 1 } } });
            coverA.StockQuantity = 1;
            db.SaveChanges();
            shelf = holds.ShelfCopiesFor(holds.GetAllOutstanding());
            Assert.Equal(1, shelf[h1.Id]);
            Assert.Equal(0, shelf[h2.Id]);

            // The older hold is cancelled: its copy moves to the next in line.
            holds.CancelHold(h1.Id);
            shelf = holds.ShelfCopiesFor(holds.GetAllOutstanding());
            Assert.Equal(1, shelf[h2.Id]);
        }
        finally
        {
            Environment.SetEnvironmentVariable("COMICPOS_DATA_DIR", null);
            Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
            try { Directory.Delete(dir, true); } catch (IOException) { }
        }
    }

    // The Holds page search: find who's holding a book, the way staff type it.
    [Fact]
    public void SearchFindsHoldsByBookCustomerOrNotes()
    {
        IssueHold Hold(string series, float number, string customer, string? notes = null) => new()
        {
            Customer = new Customer { Name = customer },
            Issue = new Issue { IssueNumber = number, Series = new Series { Name = series } },
            Notes = notes
        };
        var sonic = Hold("Sonic the Hedgehog", 92, "Jashton Colon", "paid deposit");
        var xmen = Hold("X-MEN '97", 3, "Richard Colon");

        Assert.True(IssueHoldService.MatchesSearch(sonic, "sonic 92"));
        Assert.True(IssueHoldService.MatchesSearch(sonic, "Sonic the Hedgehog #92"));
        Assert.True(IssueHoldService.MatchesSearch(sonic, "#92"));
        Assert.True(IssueHoldService.MatchesSearch(sonic, "jashton"));
        Assert.True(IssueHoldService.MatchesSearch(sonic, "deposit"));
        Assert.False(IssueHoldService.MatchesSearch(sonic, "sonic 93"));
        Assert.False(IssueHoldService.MatchesSearch(sonic, "batman"));
        Assert.True(IssueHoldService.MatchesSearch(xmen, "x-men 97"));    // the 97 is in the title
        Assert.True(IssueHoldService.MatchesSearch(xmen, "xmen 97 3"));
        Assert.True(IssueHoldService.MatchesSearch(xmen, ""));
    }
}
