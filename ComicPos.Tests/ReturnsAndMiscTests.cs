using ComicPos.Core;
using ComicPos.Core.Models;
using ComicPos.Data;
using Xunit;

namespace ComicPos.Tests;

// 2026-12-06: items with no barcode, returning part of a sale, restoring a
// backup in place, a second backup copy, and the wrong-PIN limit.
public class MiscItemPresetsTests
{
    [Fact]
    public void ReadsNameAndPriceAndSkipsLinesThatDontFit()
    {
        var items = MiscItemPresets.Parse("Back issue | 2\n  Bag & board|$0.505 \nno price here\n | 3\nFree thing | 0\nBad | -1\nWord | two");
        Assert.Equal(new[] { ("Back issue", 2m), ("Bag & board", 0.51m), ("Free thing", 0m) }, items.ToArray());
        Assert.NotEmpty(MiscItemPresets.Parse(null));   // nothing saved: the starting list
    }
}

[Collection("DataDir")]
public class ReturnsAndMiscTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "comicpos-test-" + Guid.NewGuid().ToString("N"));
    private readonly ComicDbContext _db;

    public ReturnsAndMiscTests()
    {
        Environment.SetEnvironmentVariable("COMICPOS_DATA_DIR", _dir);
        _db = new ComicDbContext();
        _db.Database.EnsureCreated();
        _db.Covers.AddRange(
            new Cover { Barcode = "111", CoverLetter = "A", Price = 3.99m, StockQuantity = 5, Issue = new Issue { IssueNumber = 1, Series = new Series { Name = "BATMAN" } } },
            new Cover { Barcode = "222", CoverLetter = "A", Price = 4.99m, StockQuantity = 5, Issue = new Issue { IssueNumber = 2, Series = new Series { Name = "ROBIN" } } });
        _db.Customers.Add(new Customer { Name = "Regular" });
        _db.SaveChanges();
    }

    public void Dispose()
    {
        _db.Dispose();
        Environment.SetEnvironmentVariable("COMICPOS_DATA_DIR", null);
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        try { Directory.Delete(_dir, true); } catch (IOException) { }
    }

    private CheckoutService Checkout() => new(_db, new InventoryService(_db), new CustomerService(_db));
    private int Stock(string barcode) => _db.Covers.Single(c => c.Barcode == barcode).StockQuantity;
    private int CustomerId => _db.Customers.Single().Id;
    private SalesReportService.Summary Today() => new SalesReportService(_db).Summarize(DateTime.Today, DateTime.Today.AddDays(1));

    // Rings up a sale the way Checkout.razor does: tax rounded, saved on the sale.
    private Sale Sell(CheckoutService checkout, int? customer, string method, decimal taxRate, params string[] barcodes)
    {
        var sale = checkout.StartSale(customer);
        foreach (var b in barcodes) checkout.ScanItem(sale, b);
        var subtotal = SaleMath.Subtotal(sale.Lines);
        sale.Tax = SaleMath.Tax(subtotal, taxRate);
        sale.PaymentMethod = method;
        if (method == "Cash") sale.CashAmount = subtotal + sale.Tax.Value;
        checkout.CompleteSale(sale);
        return sale;
    }

    [Fact]
    public void AMiscItemSellsAtAnyPriceWithoutTouchingStock()
    {
        var checkout = Checkout();
        var sale = checkout.StartSale();
        checkout.AddMiscItem(sale, "  Back issue ", 2m);
        checkout.AddMiscItem(sale, "Back issue", 2m, 2);      // same name and price: same line
        checkout.AddMiscItem(sale, "Back issue", 5m);         // a pricier one: its own line
        Assert.Throws<InvalidOperationException>(() => checkout.AddMiscItem(sale, " ", 1m));
        Assert.Throws<InvalidOperationException>(() => checkout.AddMiscItem(sale, "Snack", -1m));
        Assert.Throws<InvalidOperationException>(() => checkout.AddMiscItem(sale, "Snack", 1m, 0));
        Assert.Equal(new[] { (3, 2m), (1, 5m) }, sale.Lines.Select(l => (l.Quantity, l.PriceEach)).ToArray());
        checkout.ScanItem(sale, "111");
        sale.PaymentMethod = "Card";
        checkout.CompleteSale(sale);

        Assert.Equal(4, Stock("111"));
        var day = Today();
        Assert.Equal((3 + 1, 1, 0), (day.Other, day.Singles, day.Trades));   // not counted as trades
        Assert.Contains(day.ByPublisher, r => r.Label == "Other items" && r.Revenue == 11m);
    }

    [Fact]
    public void ReturningPartOfACashSaleRestocksAndTakesTheCashBackOut()
    {
        var checkout = Checkout();
        var sale = Sell(checkout, null, "Cash", 6.875m, "111", "222");     // 8.98 + 0.62 tax
        var batmanLine = sale.Lines.Single(l => l.Cover!.Barcode == "111").Id;

        var refund = checkout.ReturnItems(sale.Id, new Dictionary<int, int> { [batmanLine] = 1 }, "Cash", 6.875m);
        Assert.Equal(sale.Id, refund.RefundOfSaleId);
        Assert.Equal(-0.28m, refund.Tax);                 // 0.62 x 3.99/8.98 = 0.2755
        Assert.Equal(-4.27m, refund.CashAmount);
        Assert.Equal(5, Stock("111"));

        var day = Today();
        Assert.Equal((1, 1), (day.Sales, day.Returns));   // the return isn't a second sale
        Assert.Equal(4.99m, day.Revenue);
        Assert.Equal(0.34m, day.Tax);
        Assert.Equal(9.60m - 4.27m, day.Cash);
        Assert.Equal(4.27m, day.Refunded);
    }

    [Fact]
    public void YouCantReturnMoreThanWasBoughtAndTheLastReturnSquaresTheTax()
    {
        var checkout = Checkout();
        var sale = checkout.StartSale();
        checkout.ScanItem(sale, "111", 3);                 // 11.97, tax 0.82 (0.8229)
        sale.Tax = SaleMath.Tax(SaleMath.Subtotal(sale.Lines), 6.875m);
        sale.PaymentMethod = "Card";
        checkout.CompleteSale(sale);
        var line = sale.Lines.Single().Id;
        Assert.Equal(0.82m, sale.Tax);

        Assert.Throws<InvalidOperationException>(() => checkout.ReturnItems(sale.Id, new Dictionary<int, int> { [line] = 4 }, "Card", 6.875m));
        var one = checkout.ReturnItems(sale.Id, new Dictionary<int, int> { [line] = 1 }, "Card", 6.875m);
        var two = checkout.ReturnItems(sale.Id, new Dictionary<int, int> { [line] = 1 }, "Card", 6.875m);
        Assert.Equal(1, checkout.GetReturnable(sale.Id)[line]);
        Assert.Throws<InvalidOperationException>(() => checkout.ReturnItems(sale.Id, new Dictionary<int, int> { [line] = 2 }, "Card", 6.875m));
        var last = checkout.ReturnItems(sale.Id, new Dictionary<int, int> { [line] = 1 }, "Card", 6.875m);

        Assert.Equal(0.82m, -(one.Tax + two.Tax + last.Tax));   // to the cent, even though 0.82 / 3 isn't
        Assert.Equal(0, checkout.GetReturnable(sale.Id)[line]);
        var day = Today();
        Assert.Equal((0m, 0m, 0m), (day.Revenue, day.Tax, day.Card));
    }

    [Fact]
    public void AReturnToStoreCreditGivesCreditAndVoidingTheReturnTakesItBack()
    {
        var customers = new CustomerService(_db);
        var checkout = Checkout();
        var sale = Sell(checkout, CustomerId, "Card", 0m, "222");
        Assert.Throws<InvalidOperationException>(() =>
            checkout.ReturnItems(Sell(checkout, null, "Card", 0m, "111").Id, new Dictionary<int, int> { [1] = 1 }, "Store credit", 0m));  // walk-in

        var refund = checkout.ReturnItems(sale.Id, new Dictionary<int, int> { [sale.Lines.Single().Id] = 1 }, "Store credit", 0m);
        Assert.Equal(4.99m, customers.GetStoreCreditBalance(CustomerId));
        Assert.Equal(4.99m + 3.99m, Today().Card);         // both card sales stand; credit given isn't card money
        Assert.Throws<InvalidOperationException>(() => checkout.VoidSale(sale.Id));   // void the return first

        checkout.VoidSale(refund.Id);
        Assert.Equal(0m, customers.GetStoreCreditBalance(CustomerId));
        Assert.Equal(4, Stock("222"));                     // sold again, as before the return
        checkout.VoidSale(sale.Id);                        // now the sale itself can go
        Assert.Equal(5, Stock("222"));
    }

    [Fact]
    public void AsPaidGivesStoreCreditBackFirstThenTheCashPartThenCard()
    {
        var customers = new CustomerService(_db);
        customers.AdjustStoreCredit(CustomerId, 5m, "test");
        var checkout = Checkout();
        var sale = checkout.StartSale(CustomerId);
        checkout.ScanItem(sale, "111");
        checkout.ScanItem(sale, "222");                    // 8.98, no tax
        sale.Tax = 0;
        sale.StoreCreditUsed = 5m;                         // then 2.00 cash and 1.98 on card
        sale.PaymentMethod = "Split";
        sale.CashAmount = 2m;
        checkout.CompleteSale(sale);
        int Line(string barcode) => sale.Lines.Single(l => l.Cover!.Barcode == barcode).Id;

        var first = checkout.ReturnItems(sale.Id, new Dictionary<int, int> { [Line("222")] = 1 }, "As paid", 0m);
        Assert.Equal((-4.99m, 0m, "Store credit"), (first.StoreCreditUsed, first.CashAmount, first.PaymentMethod));
        var second = checkout.ReturnItems(sale.Id, new Dictionary<int, int> { [Line("111")] = 1 }, "As paid", 0m);
        Assert.Equal((-0.01m, -2m, "Split"), (second.StoreCreditUsed, second.CashAmount, second.PaymentMethod));   // 1.98 to the card

        Assert.Equal(5m, customers.GetStoreCreditBalance(CustomerId));
        var day = Today();
        Assert.Equal((0m, 0m, 8.98m), (day.Cash, day.Card, day.Refunded));
    }

    [Fact]
    public void AnExchangeTakesItemsBackAndOnlyTheDifferenceIsPaid()
    {
        var checkout = Checkout();
        var sale = Sell(checkout, null, "Cash", 10m, "111");             // 3.99 + 0.40 tax
        var back = checkout.BuildReturn(sale.Id, new Dictionary<int, int> { [sale.Lines.Single().Id] = 1 }, "Exchange", 10m);
        Assert.Equal((-0.40m, 0m, 0m), (back.Tax, back.CashAmount, back.StoreCreditUsed));

        // What Checkout does: the returned items join the new ones in one sale.
        var swap = checkout.StartSale();
        checkout.ScanItem(swap, "222");
        swap.RefundOfSaleId = sale.Id;
        swap.Lines.AddRange(back.Lines);
        checkout.ScanItem(swap, "111");                    // the same book again is a new line, not -1 + 1
        Assert.Equal(3, swap.Lines.Count);
        swap.Lines.RemoveAt(2);
        swap.Tax = SaleMath.Tax(4.99m, 10m) + back.Tax;    // new items at today's rate, minus the tax given back
        swap.PaymentMethod = "Cash";
        swap.CashAmount = SaleMath.Subtotal(swap.Lines) + swap.Tax.Value;
        Assert.Equal(1.10m, swap.CashAmount);
        checkout.CompleteSale(swap);

        Assert.Equal((5, 4), (Stock("111"), Stock("222")));
        Assert.Equal(0, checkout.GetReturnable(sale.Id).Values.Single());
        var day = Today();
        Assert.Equal((4.99m, 0.50m, 4.39m + 1.10m, 0m), (day.Revenue, day.Tax, day.Cash, day.Refunded));

        // What was bought in the exchange can come back too (tax at today's rate).
        var newLine = checkout.GetReturnable(swap.Id).Single();
        Assert.Equal(1, newLine.Value);
        var refund = checkout.ReturnItems(swap.Id, new Dictionary<int, int> { [newLine.Key] = 1 }, "Cash", 10m);
        Assert.Equal(-5.49m, refund.CashAmount);
        Assert.Equal(5, Stock("222"));
    }

    [Fact]
    public void ACustomersHistoryShowsWhatTheyKept()
    {
        var checkout = Checkout();
        var sale = Sell(checkout, CustomerId, "Card", 0m, "111", "111", "222");
        var batman = sale.Lines.Single(l => l.Cover!.Barcode == "111");
        checkout.ReturnItems(sale.Id, new Dictionary<int, int> { [batman.Id] = 1 }, "Card", 0m);
        checkout.ReturnItems(sale.Id, new Dictionary<int, int> { [sale.Lines.Single(l => l.Cover!.Barcode == "222").Id] = 1 }, "Card", 0m);

        var history = new SalesHistoryService(_db).GetHistoryForCustomer(CustomerId);
        Assert.Equal(new[] { ("111", 1) }, history.Select(l => (l.Cover!.Barcode, l.Quantity)).ToArray());
        Assert.Equal(2, batman.Quantity);                  // the sale itself still says 2
    }

    [Fact]
    public void RestorePutsABackupBackWhileRunningAndKeepsTheStateBeforeIt()
    {
        var checkout = Checkout();
        var backups = new BackupService(_db);
        var sale = Sell(checkout, null, "Cash", 0m, "111");
        var name = Path.GetFileName(backups.BackupNow());

        checkout.VoidSale(sale.Id);
        Assert.Throws<InvalidOperationException>(() => backups.Restore("..\\comic_pos.db"));
        Assert.Throws<InvalidOperationException>(() => backups.Restore("not-there.db"));

        var before = backups.Restore(name);
        Assert.False(_db.Sales.Single().IsVoided);
        Assert.Equal(4, Stock("111"));
        Assert.Contains("before_restore", before);
        Assert.Contains(backups.ListBackups(), b => b.Name == Path.GetFileName(before));
    }

    [Fact]
    public void EachBackupIsAlsoCopiedAndACopyThatFailsDoesntFailTheBackup()
    {
        var settings = new StoreSettingsService();
        var copies = Path.Combine(_dir, "second copy");
        var store = settings.Load();
        store.BackupCopyFolder = copies;
        settings.Save(store);
        var backups = new BackupService(_db);

        var path = backups.BackupNow();
        Assert.Null(backups.CopyProblem);
        Assert.True(File.Exists(Path.Combine(copies, Path.GetFileName(path))));

        var blocker = Path.Combine(_dir, "a file, not a folder");
        File.WriteAllText(blocker, "");
        store.BackupCopyFolder = blocker;
        settings.Save(store);
        var second = backups.BackupNow();                 // doesn't throw
        Assert.True(File.Exists(second));
        Assert.NotNull(backups.CopyProblem);
    }

    [Fact]
    public void FiveWrongPinsMakeTheWorkerWaitEvenWithTheRightOne()
    {
        var workers = new WorkerService(_db);
        var sam = workers.AddWorker("Sam", "2468");
        for (var i = 0; i < 4; i++) Assert.Null(workers.TryLogin(sam.Id, "0000"));
        Assert.Null(workers.PinLockedFor(sam.Id));           // 4 wrong: no wait yet
        Assert.NotNull(workers.TryLogin(sam.Id, "2468"));    // and a right one clears the count
        for (var i = 0; i < 5; i++) Assert.Null(workers.TryLogin(sam.Id, "0000"));
        Assert.InRange(workers.PinLockedFor(sam.Id)!.Value.TotalSeconds, 25, 30);
        Assert.Null(workers.TryLogin(sam.Id, "2468"));       // locked: even the right PIN waits
    }
}
