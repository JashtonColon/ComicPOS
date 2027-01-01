using ComicPos.Core;
using ComicPos.Core.Models;
using ComicPos.Data;
using Xunit;

namespace ComicPos.Tests;

// 2027-01-01: the Secret Wars Premier Collection was in Series Browse but
// "not found" at checkout - the scanner adds the book's price barcode (51499).
[Collection("DataDir")]
public class BookBarcodeTests : IDisposable
{
    private const string Isbn = "9781302970291", Scanned = Isbn + "51499";
    private const string Comic1 = "75960620100100111", Comic2 = "75960620100100211"; // same UPC, issues 1 and 2

    private readonly string _dir = Path.Combine(Path.GetTempPath(), "comicpos-test-" + Guid.NewGuid().ToString("N"));
    private readonly ComicDbContext _db;
    private readonly InventoryService _inventory;

    public BookBarcodeTests()
    {
        Environment.SetEnvironmentVariable("COMICPOS_DATA_DIR", _dir);
        _db = new ComicDbContext();
        _db.Database.EnsureCreated();
        _inventory = new InventoryService(_db);
        var series = new Series { Name = "X-MEN" };
        _db.Covers.AddRange(
            new Cover { Barcode = Isbn, CoverLetter = "A", Price = 14.99m, Issue = new Issue { IssueNumber = 1, Type = IssueType.CollectedEdition, Series = new Series { Name = "SECRET WARS" } } },
            new Cover { Barcode = Comic1, CoverLetter = "A", Price = 3.99m, Issue = new Issue { IssueNumber = 1, Series = series } },
            new Cover { Barcode = Comic2, CoverLetter = "A", Price = 3.99m, Issue = new Issue { IssueNumber = 2, Series = series } });
        _db.SaveChanges();
    }

    public void Dispose()
    {
        _db.Dispose();
        Environment.SetEnvironmentVariable("COMICPOS_DATA_DIR", null);
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        try { Directory.Delete(_dir, true); } catch (IOException) { }
    }

    [Theory]
    [InlineData(Scanned, Isbn)]
    [InlineData(" 9781302970291 51499 ", Isbn)]
    [InlineData("978-1-302-97029-1", Isbn)]
    [InlineData(Isbn, Isbn)]
    [InlineData(Isbn + "5149", Isbn)]               // any length after the ISBN, not just 5 digits
    [InlineData(Isbn + "5149900", Isbn)]
    [InlineData(Isbn + "+51499", Isbn)]
    [InlineData("]E0" + Scanned, Isbn)]             // the scanner's own code in front
    [InlineData("0" + Scanned, Isbn)]
    [InlineData("978130297029251499", "978130297029251499")]  // misread digit: checksum is wrong, left alone
    [InlineData("09781302970291001", "09781302970291001")]    // 17 digits is a comic, whatever is inside it
    [InlineData(Isbn + "#B", Isbn + "#B")]
    [InlineData(Comic1, Comic1)]                    // a comic's add-on is its issue number: kept
    [InlineData("LUN-0126DC001", "LUN-0126DC001")]
    [InlineData(null, "")]
    public void OnlyABooksPriceIsDropped(string? scanned, string expected) => Assert.Equal(expected, ScanCode.Clean(scanned));

    [Fact]
    public void ABookScansAtCheckoutWithOrWithoutItsPriceBarcode()
    {
        var checkout = new CheckoutService(_db, _inventory, new CustomerService(_db));
        var sale = checkout.StartSale();
        Assert.True(checkout.ScanItem(sale, Scanned));
        Assert.True(checkout.ScanItem(sale, Isbn));
        var line = Assert.Single(sale.Lines);
        Assert.Equal((Isbn, 2, 14.99m), (line.Cover!.Barcode, line.Quantity, line.PriceEach));
    }

    [Fact]
    public void TwoIssuesOfAComicStayApart()
    {
        Assert.Equal(1f, _inventory.FindByBarcode(Comic1)!.Issue.IssueNumber);
        Assert.Equal(2f, _inventory.FindByBarcode(Comic2)!.Issue.IssueNumber);
    }

    [Fact]
    public void ReceivingABookByScanRestocksItInsteadOfAddingASecondCopy()
    {
        _inventory.AddOrUpdateItem("SECRET WARS", 2025, 1, IssueType.CollectedEdition, "Marvel", null, null, "A", Scanned, 14.99m, 4, null);
        Assert.Equal(4, _db.Covers.Single(c => c.Barcode.StartsWith(Isbn)).StockQuantity);
    }
}
