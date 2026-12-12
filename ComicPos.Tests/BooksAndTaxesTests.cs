using ComicPos.Core;
using ComicPos.Core.Models;
using ComicPos.Data;
using Xunit;

namespace ComicPos.Tests;

// 2026-12-12: what the store needs for its books and taxes - item cost,
// inventory value, profit, tax-exempt sales, write-offs, store credit owed
// and the accountant's export.
[Collection("DataDir")]
public class BooksAndTaxesTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "comicpos-test-" + Guid.NewGuid().ToString("N"));
    private readonly ComicDbContext _db;
    private readonly StoreSettings _store = new() { LunarDiscountPercent = 50, PrhDiscountPercent = 45, OtherDiscountPercent = 40 };

    public BooksAndTaxesTests()
    {
        Environment.SetEnvironmentVariable("COMICPOS_DATA_DIR", _dir);
        _db = new ComicDbContext();
        _db.Database.EnsureCreated();
        _db.Covers.AddRange(
            new Cover { Barcode = "LUN", CoverLetter = "A", Price = 4m, StockQuantity = 10, Distributor = "Lunar", Issue = new Issue { IssueNumber = 1, Publisher = "DC", Series = new Series { Name = "BATMAN" } } },
            new Cover { Barcode = "PRH", CoverLetter = "A", Price = 10m, StockQuantity = 3, Distributor = "PRH", Cost = 5.25m, Issue = new Issue { IssueNumber = 1, Publisher = "Marvel", Series = new Series { Name = "X-MEN" } } });
        _db.Figures.Add(new Figure { Name = "Groot", Barcode = "FIG", Price = 20m, StockQuantity = 2 });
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

    private BookkeepingService Books()
    {
        var settings = new StoreSettingsService();
        settings.Save(_store);
        return new BookkeepingService(_db, settings);
    }

    private CheckoutService Checkout() => new(_db, new InventoryService(_db), new CustomerService(_db));
    private Cover Cover(string barcode) => _db.Covers.Single(c => c.Barcode == barcode);

    private Sale Sell(params string[] barcodes)
    {
        var checkout = Checkout();
        var sale = checkout.StartSale();
        foreach (var b in barcodes) checkout.ScanItem(sale, b);
        sale.PaymentMethod = "Card";
        sale.Tax = 0;
        checkout.CompleteSale(sale);
        return sale;
    }

    // --- 1. Item cost ---

    [Fact]
    public void CostIsTypedInOrEstimatedFromTheDistributorDiscount()
    {
        Assert.Equal(2m, CostMath.OfCover(Cover("LUN"), _store));       // $4 Lunar at 50% off
        Assert.Equal(5.25m, CostMath.OfCover(Cover("PRH"), _store));    // typed in wins
        Assert.Equal(12m, CostMath.OfFigure(_db.Figures.Single(), _store)); // $20 at the "other" 40%
        Assert.Equal(1.5m, CostMath.OfLine(new SaleLine { Description = "Bag", PriceEach = 2.5m, Quantity = 1 }, _store));
    }

    [Fact]
    public void SaleKeepsTheCostItWasSoldAtAndAReturnCarriesIt()
    {
        var sale = Sell("PRH", "LUN");
        Assert.Equal(5.25m, sale.Lines.Single(l => l.Cover!.Barcode == "PRH").CostEach);
        Assert.Null(sale.Lines.Single(l => l.Cover!.Barcode == "LUN").CostEach);   // no cost typed in: estimated in reports

        Cover("PRH").Cost = 9m;   // a later price change doesn't rewrite the old sale
        _db.SaveChanges();
        Assert.Equal(5.25m, _db.SaleLines.Single(l => l.Cover!.Barcode == "PRH").CostEach);

        var line = sale.Lines.Single(l => l.Cover!.Barcode == "PRH");
        var refund = Checkout().ReturnItems(sale.Id, new Dictionary<int, int> { [line.Id] = 1 }, "Card", 0);
        Assert.Equal(5.25m, refund.Lines.Single().CostEach);
        Assert.Equal(-5.25m, CostMath.LineCost(refund.Lines.Single(), _store));
    }

    // --- 2. Inventory value ---

    [Fact]
    public void InventoryValueIsCopiesTimesCostAndSkipsOversoldItems()
    {
        _db.Covers.Add(new Cover { Barcode = "OVER", CoverLetter = "A", Price = 5m, StockQuantity = -2, Issue = new Issue { IssueNumber = 9, Series = new Series { Name = "OVERSOLD" } } });
        _db.SaveChanges();
        var books = Books();
        var v = books.GetInventoryValue();
        Assert.Equal(15, v.Copies);
        Assert.Equal(20m + 15.75m + 24m, v.Cost);      // 10 x $2 Lunar estimate, 3 x $5.25 typed, 2 x $12 figure
        Assert.Equal(40m + 30m + 40m, v.Retail);
        Assert.Equal(12, v.EstimatedCopies);
        Assert.Equal(new[] { "Figures", "DC", "Marvel" }, v.ByGroup.Select(r => r.Label));   // highest cost first: $24, $20, $15.75
        var csv = books.InventoryValueCsv(v);
        Assert.Contains("Total,,,,15,,,59.75,,110.00", csv);
    }

    [Fact]
    public void CsvFieldsCantRunAsSpreadsheetFormulas()
    {
        Assert.Equal("'=HYPERLINK(1)", BookkeepingService.Csv("=HYPERLINK(1)"));
        Assert.Equal("\"'=SUM(A1,A2)\"", BookkeepingService.Csv("=SUM(A1,A2)"));
        Assert.Equal("\"BATMAN, VOL 2\"", BookkeepingService.Csv("BATMAN, VOL 2"));
    }

    // --- 3. Profit ---

    private SalesReportService.Summary Today()
    {
        var settings = new StoreSettingsService();
        settings.Save(_store);
        return new SalesReportService(_db, settings).Summarize(DateTime.Today, DateTime.Today.AddDays(1));
    }

    [Fact]
    public void ProfitIsRevenueMinusCostAndReturnsTakeTheirCostBack()
    {
        var sale = Sell("LUN", "LUN", "PRH");
        var s = Today();
        Assert.Equal(18m, s.Revenue);
        Assert.Equal(9.25m, s.Cost);              // 2 x $2 estimated + $5.25 typed in
        Assert.Equal(8.75m, s.Profit);
        Assert.Equal(48.6m, s.MarginPercent);
        var dc = s.ByPublisher.Single(r => r.Label == "DC");
        Assert.Equal((8m, 4m), (dc.Revenue, dc.Profit));

        var prh = sale.Lines.Single(l => l.Cover!.Barcode == "PRH");
        Checkout().ReturnItems(sale.Id, new Dictionary<int, int> { [prh.Id] = 1 }, "Card", 0);
        s = Today();
        Assert.Equal(8m, s.Revenue);
        Assert.Equal(4m, s.Cost);
        Assert.Equal(4m, s.Profit);
    }

    // --- 4. Tax-exempt customers ---

    [Fact]
    public void ExemptCustomerPaysNoTaxGetsNoneBackAndIsReportedApart()
    {
        var customer = _db.Customers.Single();
        customer.TaxExempt = true;
        customer.TaxExemptCertificate = "RS-123";
        _db.SaveChanges();
        var checkout = Checkout();
        Assert.True(checkout.IsTaxExempt(customer.Id));
        Assert.False(checkout.IsTaxExempt(null));

        // Checkout.razor charges tax at rate 0 when IsTaxExempt; CompleteSale freezes the flag.
        var sale = checkout.StartSale(customer.Id);
        checkout.ScanItem(sale, "PRH");
        checkout.ScanItem(sale, "LUN");
        sale.Tax = 0;
        sale.PaymentMethod = "Card";
        checkout.CompleteSale(sale);
        Assert.True(sale.TaxExempt);

        // A partial return at a 10% store rate still gives no tax back.
        var prh = sale.Lines.Single(l => l.Cover!.Barcode == "PRH");
        var refund = Checkout().ReturnItems(sale.Id, new Dictionary<int, int> { [prh.Id] = 1 }, "Card", 10m);
        Assert.Equal(0m, refund.Tax);
        Assert.True(refund.TaxExempt);

        Sell("LUN");   // a walk-in: taxable
        var s = Today();
        Assert.Equal(4m, s.ExemptSales);     // $14 sold exempt, $10 of it returned
        Assert.Equal(8m, s.Revenue);
    }

    // --- 5. Write-offs ---

    [Fact]
    public void WriteOffTakesStockOutAtCostAndNeedsAReason()
    {
        var books = Books();
        var w = books.WriteOff(Cover("LUN").Id, null, 3, "Damaged", " water leak ", "Sam");
        Assert.Equal(7, Cover("LUN").StockQuantity);
        Assert.Equal((2m, "water leak", "BATMAN #1 Cover A (main)"), (w.CostEach, w.Note, w.Title));
        books.WriteOff(null, _db.Figures.Single().Id, 1, "Stolen", null, "Sam");
        Assert.Equal(1, _db.Figures.Single().StockQuantity);

        Assert.Throws<InvalidOperationException>(() => books.WriteOff(Cover("LUN").Id, null, 1, "", null, null));
        Assert.Throws<InvalidOperationException>(() => books.WriteOff(Cover("LUN").Id, null, 0, "Lost", null, null));
        Assert.Throws<InvalidOperationException>(() => books.WriteOff(null, null, 1, "Lost", null, null));

        var list = books.GetWriteOffs(DateTime.Today, DateTime.Today.AddDays(1));
        Assert.Equal(2, list.Count);
        Assert.Equal(6m + 12m, list.Sum(x => x.CostEach * x.Quantity));
    }

    // --- 6. Store credit owed ---

    [Fact]
    public void StoreCreditOwedIsTheLedgerSummedUpToADate()
    {
        var customers = new CustomerService(_db);
        var regular = _db.Customers.Single();
        var other = new Customer { Name = "Spent it all" };
        _db.Customers.Add(other);
        _db.SaveChanges();
        customers.AdjustStoreCredit(regular.Id, 25m, "Gift card");
        customers.AdjustStoreCredit(other.Id, 10m, "Return");
        customers.AdjustStoreCredit(other.Id, -10m, "Used on sale");
        _db.StoreCreditTransactions.Add(new StoreCreditTransaction { CustomerId = regular.Id, Amount = 5m, Reason = "Loyalty", CreatedAt = DateTime.Today.AddYears(1) });
        _db.SaveChanges();

        var owed = Books().GetStoreCreditOwed(DateTime.Today.AddDays(1));
        Assert.Equal(new[] { ("Regular", 25m) }, owed.Select(c => (c.Name, c.Balance)));   // $0 balances left out; next year's not yet
        Assert.Equal(30m, Books().GetStoreCreditOwed().Single().Balance);
    }

    // --- 7. Accountant's export ---

    [Fact]
    public void JournalBalancesEveryDayWhateverHappened()
    {
        var checkout = Checkout();
        var customers = new CustomerService(_db);
        var customerId = _db.Customers.Single().Id;
        // Cash sale with 10% tax: $8 + $0.80.
        var cashSale = checkout.StartSale();
        checkout.ScanItem(cashSale, "LUN", 2);
        (cashSale.Tax, cashSale.PaymentMethod, cashSale.CashAmount) = (0.8m, "Cash", 8.8m);
        checkout.CompleteSale(cashSale);
        // A $20 gift card on card, then $11 of it spent on the X-Men book ($10 + $1 tax).
        checkout.SellStoreCredit(customerId, 20m, "Card", "Gift card");
        var creditSale = checkout.StartSale(customerId);
        checkout.ScanItem(creditSale, "PRH");
        creditSale.Tax = 1m;
        checkout.ApplyStoreCredit(creditSale, 11m);
        creditSale.PaymentMethod = "Store credit";
        checkout.CompleteSale(creditSale);
        // That book comes back as store credit; a loyalty reward; a damaged copy.
        var prh = creditSale.Lines.Single();
        checkout.ReturnItems(creditSale.Id, new Dictionary<int, int> { [prh.Id] = 1 }, "Store credit", 10m);
        customers.AdjustStoreCredit(customerId, 5m, "Loyalty reward");
        Books().WriteOff(Cover("LUN").Id, null, 1, "Damaged", null, null);

        var today = DateOnly.FromDateTime(DateTime.Today);
        var journal = Books().Journal(today, today);
        Assert.Equal(journal.Sum(l => l.Debit), journal.Sum(l => l.Credit));
        decimal Net(string account) => journal.Where(l => l.Account == account).Sum(l => l.Credit - l.Debit);
        Assert.Equal(8m, Net(BookkeepingService.IncomeAccount));        // $8 + $10 - $10 returned
        Assert.Equal(0.8m, Net(BookkeepingService.TaxAccount));         // $1 charged then given back
        Assert.Equal(-8.8m, Net(BookkeepingService.CashAccount));
        Assert.Equal(-20m, Net(BookkeepingService.CardAccount));
        Assert.Equal(20m - 11m + 11m + 5m, Net(BookkeepingService.CreditOwedAccount));   // matches the ledger
        Assert.Equal(25m, Books().GetStoreCreditOwed().Single().Balance);
        Assert.Equal(-2m, Net(BookkeepingService.ShrinkAccount));
        Assert.Equal(4m + 2m, Net(BookkeepingService.InventoryAccount));  // 2 sold at $2 estimate, 1 written off

        var csv = Books().JournalCsv(today, today).Split("\r\n");
        Assert.Equal("Journal No,Journal Date,Account,Debits,Credits,Description", csv[0]);
        Assert.StartsWith($"{today:yyyyMMdd},{today:MM/dd/yyyy},Cash on hand,8.80,,", csv[1]);
        Assert.Empty(Books().Journal(today.AddDays(1), today.AddDays(1)));   // a day with nothing: no lines
    }
}
