using ComicPos.Core;
using ComicPos.Core.Models;
using ComicPos.Core.Services;
using Microsoft.EntityFrameworkCore;

namespace ComicPos.Data;

public class CheckoutService : ICheckoutService
{
    private readonly ComicDbContext _db;
    private readonly IInventoryService _inventory;
    private readonly ICustomerService _customers;
    private readonly IStoreSettingsService? _settings;

    // settings is optional: without it (the WinForms app, older tests) there's
    // no bin or sale-day discount, only the customer's own.
    public CheckoutService(ComicDbContext db, IInventoryService inventory, ICustomerService customers, IStoreSettingsService? settings = null)
    {
        _db = db;
        _inventory = inventory;
        _customers = customers;
        _settings = settings;
    }

    private decimal ItemDiscount(Cover? cover) =>
        cover == null || _settings == null ? 0 : SaleMath.ItemDiscount(cover, _settings.Load(), DateTime.Now);

    private decimal LineDiscount(SaleLine line) =>
        _settings == null ? 0 : SaleMath.LineDiscount(line, _settings.Load(), DateTime.Now);

    public void ApplyStoreCredit(Sale sale, decimal amount)
    {
        if (!sale.CustomerId.HasValue)
            throw new InvalidOperationException("Store credit can only be applied to a sale with a customer attached.");
        if (amount < 0)
            throw new InvalidOperationException("Store credit amount can't be negative.");

        var balance = _customers.GetStoreCreditBalance(sale.CustomerId.Value);
        if (amount > balance)
            throw new InvalidOperationException($"This customer only has {balance:C} in store credit available.");

        sale.StoreCreditUsed = amount;
    }

    public Sale StartSale(int? customerId = null)
    {
        return new Sale { CustomerId = customerId };
    }

    public bool ScanItem(Sale sale, string barcode, int quantity = 1)
    {
        var cover = _inventory.FindByBarcode(barcode);
        if (cover == null)
            return ScanFigure(sale, barcode, quantity);

        var existingLine = sale.Lines.FirstOrDefault(l => l.CoverId == cover.Id && l.ReturnedFromLineId == null);
        if (existingLine != null)
        {
            existingLine.Quantity += quantity;
        }
        else
        {
            sale.Lines.Add(new SaleLine
            {
                Cover = cover,
                CoverId = cover.Id,
                Quantity = quantity,
                PriceEach = cover.Price,
                DiscountPercent = Math.Max(DiscountFor(sale.CustomerId), ItemDiscount(cover))
            });
        }

        return true;
    }

    // Not a comic: a figure (JBK merchandise), by its barcode.
    private bool ScanFigure(Sale sale, string barcode, int quantity)
    {
        var code = barcode.Trim();
        var figure = _db.Figures.FirstOrDefault(f => f.Barcode == code);
        if (figure == null) return false;
        var line = sale.Lines.FirstOrDefault(l => l.FigureId == figure.Id && l.ReturnedFromLineId == null);
        if (line != null) line.Quantity += quantity;
        else sale.Lines.Add(new SaleLine { Figure = figure, FigureId = figure.Id, Quantity = quantity, PriceEach = figure.Price, DiscountPercent = DiscountFor(sale.CustomerId) });
        return true;
    }

    // Something with no barcode (2026-12-06): a back issue, bags & boards, a
    // snack. Rung up by name at whatever price; no stock to take. The same name
    // and price again just adds to that line.
    public void AddMiscItem(Sale sale, string description, decimal price, int quantity = 1)
    {
        var name = description.Trim();
        if (name.Length == 0) throw new InvalidOperationException("Give the item a name.");
        if (price < 0) throw new InvalidOperationException("The price can't be negative.");
        if (quantity < 1) throw new InvalidOperationException("The quantity has to be at least 1.");
        price = SaleMath.Cents(price);
        var line = sale.Lines.FirstOrDefault(l => l.CoverId == null && l.FigureId == null && l.ReturnedFromLineId == null && l.Description == name && l.PriceEach == price);
        if (line != null) line.Quantity += quantity;
        else
        {
            line = new SaleLine { Description = name, Quantity = quantity, PriceEach = price };
            line.DiscountPercent = Math.Max(DiscountFor(sale.CustomerId), LineDiscount(line)); // a loose back issue on sale day
            sale.Lines.Add(line);
        }
    }

    // Moves the sale to another customer (or walk-in, null). Lines still at the
    // discount they'd get automatically take the new one (the bigger of the new
    // customer's and the item's own bin/sale discount); a line changed by hand keeps its own.
    public void SetCustomer(Sale sale, int? customerId)
    {
        var oldPct = DiscountFor(sale.CustomerId);
        var newPct = DiscountFor(customerId);
        sale.CustomerId = customerId;
        foreach (var line in sale.Lines.Where(l => l.ReturnedFromLineId == null))
        {
            var item = LineDiscount(line);
            if (line.DiscountPercent == Math.Max(oldPct, item)) line.DiscountPercent = Math.Max(newPct, item);
        }
    }

    public bool IsTaxExempt(int? customerId) =>
        customerId is int id && _customers.FindById(id)?.TaxExempt == true;

    private decimal DiscountFor(int? customerId) =>
        customerId is int id ? Math.Clamp(_customers.FindById(id)?.DiscountPercent ?? 0, 0, 100) : 0;

    public void CompleteSale(Sale sale)
    {
        // Dated when paid: the cart may have been started hours (or a night) ago,
        // and End of Day counts the drawer by this date.
        sale.SoldAt = DateTime.Now;
        // Re-checked here, not just when applied: another register or the
        // Customers page may have spent the same credit in the meantime.
        if (sale.StoreCreditUsed > 0 && sale.CustomerId is int creditCustomer)
        {
            var balance = _customers.GetStoreCreditBalance(creditCustomer);
            if (sale.StoreCreditUsed > balance)
                throw new InvalidOperationException($"This customer only has {balance:C} in store credit now. Take the credit off and apply it again.");
        }
        // Deduct the full quantity sold, even past zero. Clamping this at 0
        // used to throw away the real oversell amount (stock=2, sell 5 ->
        // clamped to 0), which made VoidSale's symmetric "+= line.Quantity"
        // restore inflate stock on void (0 + 5 = 5 instead of back to 2).
        // Letting stock go negative keeps deduct/restore exact opposites of
        // each other and doubles as an honest "oversold by N" signal.
        foreach (var line in sale.Lines)
        {
            if (line.Cover != null) line.Cover.StockQuantity -= line.Quantity;
            if (line.Figure != null) line.Figure.StockQuantity -= line.Quantity;
            // Freeze what it cost now; a returned line already carries its sale's cost.
            if (line.ReturnedFromLineId == null) line.CostEach ??= line.Cover?.Cost ?? line.Figure?.Cost;
        }
        // Anything new being bought: exempt if the customer is. A plain return keeps its sale's flag (BuildReturn).
        if (sale.Lines.Any(l => l.ReturnedFromLineId == null)) sale.TaxExempt = IsTaxExempt(sale.CustomerId);

        _db.Sales.Add(sale);
        try
        {
            _db.SaveChanges();
        }
        catch (Exception ex)
        {
            // Same cascading-failure risk documented on AutoFetchService.
            // TrySaveChanges, and sharper here: this DbContext is scoped
            // PER CIRCUIT in Blazor Server - one instance for a customer's
            // ENTIRE browsing session on the Checkout page, not just this
            // one click (see Program.cs's AddDbContext<ComicDbContext>
            // comment). Without clearing the tracker, a save failure here
            // would leave this half-applied sale tracked and poison every
            // later save this same browser tab makes for the rest of the
            // session - not just the next checkout attempt, but anything
            // else this circuit's services touch. Confirmed 2026-11-24:
            // this is also what was making the Low Stock Warning modal's
            // Yes/No/X buttons all look "broken" at once - CompleteSale
            // threw here uncaught, which crashed the whole Blazor Server
            // circuit (not just this one button), so EVERY button on the
            // page stopped responding until the page was reloaded. Now
            // caught and re-thrown as a plain message Checkout.razor's
            // FinishSale can show in _completeError instead.
            _db.ChangeTracker.Clear();
            throw new InvalidOperationException($"Couldn't save this sale: {ex.Message}", ex);
        }

        // The ledger debit is written AFTER the sale itself is saved, not
        // before - StoreCreditTransaction.SaleId wants the sale's real,
        // database-assigned Id, which doesn't exist until this
        // SaveChanges above runs. The balance was re-checked at the top.
        if (sale.StoreCreditUsed != 0 && sale.CustomerId.HasValue)
        {
            _customers.AdjustStoreCredit(sale.CustomerId.Value, -sale.StoreCreditUsed,
                sale.StoreCreditUsed > 0 ? "Used on sale" : $"Return from sale #{sale.RefundOfSaleId}", sale.Id);
        }

        if (sale.CustomerId.HasValue)
            FulfillMatchingHolds(sale);
    }

    // The customer buying the exact issue + cover they had held IS the
    // pickup, so close those holds instead of leaving them "outstanding"
    // forever. Exact cover letter only: a hold for Cover A isn't picked up
    // by buying Cover B - staff can still close that one by hand from
    // Inventory. Oldest hold first; a hold is closed only once enough
    // copies were bought to cover its whole quantity.
    // Each closed hold records FulfilledBySaleId, so VoidSale can reopen them.
    private void FulfillMatchingHolds(Sale sale)
    {
        var customerId = sale.CustomerId!.Value;
        var changed = false;
        foreach (var group in sale.Lines.Where(l => l.Cover != null).GroupBy(l => (l.Cover!.IssueId, Letter: l.Cover.CoverLetter.Trim().ToUpperInvariant())))
        {
            var remaining = group.Sum(l => l.Quantity);
            var holds = _db.IssueHolds
                .Where(h => h.CustomerId == customerId && h.IssueId == group.Key.IssueId
                            && h.CoverLetter == group.Key.Letter && !h.IsFulfilled && !h.IsCancelled)
                .OrderBy(h => h.CreatedAt)
                .ToList();
            foreach (var hold in holds)
            {
                if (remaining < hold.Quantity) break;
                remaining -= hold.Quantity;
                hold.IsFulfilled = true;
                hold.FulfilledAt = DateTime.Now;
                hold.FulfilledBySaleId = sale.Id;
                changed = true;
            }
        }
        // The sale is already saved; a failure here must not look like a failed sale.
        if (!changed) return;
        try { _db.SaveChanges(); }
        catch { _db.ChangeTracker.Clear(); }
    }

    public List<string> GetLowStockWarnings(Sale sale)
    {
        var warnings = new List<string>();
        foreach (var line in sale.Lines)
        {
            if (line.Figure is { } f && line.Quantity > f.StockQuantity)
                warnings.Add($"{f.Name}: only {f.StockQuantity} in stock, selling {line.Quantity}");
            else if (line.Cover is { } c && line.Quantity > c.StockQuantity)
                warnings.Add($"{c.Issue.Series.Name} #{c.Issue.IssueNumber} Cover {c.CoverLetter}: only {c.StockQuantity} in stock, selling {line.Quantity}");
        }
        return warnings;
    }

    public decimal AwardLoyalty(Sale sale, decimal everyDollars, decimal rewardDollars, DateTime countFrom)
    {
        if (sale.CustomerId is not int customerId || everyDollars <= 0 || rewardDollars <= 0) return 0;
        var thisSale = SaleMath.Subtotal(sale.Lines);
        if (thisSale <= 0) return 0;
        var customer = _db.Customers.Find(customerId);
        if (customer == null) return 0;
        var spent = _db.SaleLines.Where(l => l.Sale.CustomerId == customerId && !l.Sale.IsVoided && l.Sale.SoldAt >= countFrom).ToList().Sum(SaleMath.LineTotal);
        // shortcut: LoyaltyStepsPaid isn't reset if loyalty is turned off and on again; reset it then if stores do that.
        var steps = (int)Math.Floor(spent / everyDollars) - customer.LoyaltyStepsPaid;
        if (steps <= 0) return 0;
        customer.LoyaltyStepsPaid += steps;
        _db.SaveChanges();
        var reward = SaleMath.Cents(steps * rewardDollars);
        _customers.AdjustStoreCredit(customerId, reward, $"Loyalty reward ({steps * everyDollars:C} spent)", sale.Id);
        return reward;
    }

    // StoreCreditUsed < 0 is credit given, the way a return to store credit records it.
    public Sale SellStoreCredit(int customerId, decimal amount, string paymentMethod, string reason, string? servedBy = null, int? forHoldId = null)
    {
        amount = SaleMath.Cents(amount);
        if (amount <= 0) throw new InvalidOperationException("The amount has to be more than $0.");
        if (paymentMethod is not ("Cash" or "Card")) throw new InvalidOperationException("Pay by cash or card.");
        var sale = new Sale
        {
            CustomerId = customerId,
            PaymentMethod = paymentMethod,
            CashAmount = paymentMethod == "Cash" ? amount : 0,
            Tax = 0,
            StoreCreditUsed = -amount,
            ServedBy = servedBy,
            DepositForHoldId = forHoldId,
        };
        _db.Sales.Add(sale);
        _db.SaveChanges();
        _customers.AdjustStoreCredit(customerId, amount, reason, sale.Id);
        return sale;
    }

    public void VoidSale(int saleId)
    {
        var sale = _db.Sales
            .Include(s => s.Lines)
            .ThenInclude(l => l.Cover)
            .Include(s => s.Lines).ThenInclude(l => l.Figure)
            .FirstOrDefault(s => s.Id == saleId);

        if (sale == null)
            throw new InvalidOperationException($"Sale {saleId} not found.");

        if (sale.IsVoided)
            throw new InvalidOperationException("This sale is already voided.");
        // Its returns already put some stock and money back; voiding the whole
        // sale on top would put it back twice.
        if (_db.Sales.Any(r => r.RefundOfSaleId == saleId && !r.IsVoided))
            throw new InvalidOperationException("This sale has returns. Void those first, then the sale.");

        foreach (var line in sale.Lines)
        {
            if (line.Cover != null) line.Cover.StockQuantity += line.Quantity;
            if (line.Figure != null) line.Figure.StockQuantity += line.Quantity;
        }

        // The customer didn't keep the books, so holds this sale picked up
        // are outstanding again (only ones checkout closed, never manual ones).
        foreach (var hold in _db.IssueHolds.Where(h => h.FulfilledBySaleId == sale.Id))
        {
            hold.IsFulfilled = false;
            hold.FulfilledAt = null;
            hold.FulfilledBySaleId = null;
        }
        // A voided deposit wasn't paid after all (StoreCreditUsed is minus the deposit).
        if (sale.DepositForHoldId is int depositHold && _db.IssueHolds.Find(depositHold) is { } paidHold)
            paidHold.DepositAmount = Math.Max(0, paidHold.DepositAmount + sale.StoreCreditUsed);

        sale.IsVoided = true;
        _db.SaveChanges();

        // Symmetric with CompleteSale's debit above - any store credit
        // this sale used comes back to the customer the same way stock
        // comes back to inventory, rather than being quietly lost.
        // A voided return takes back the credit it gave (StoreCreditUsed < 0).
        if (sale.StoreCreditUsed != 0 && sale.CustomerId.HasValue)
        {
            _customers.AdjustStoreCredit(sale.CustomerId.Value, sale.StoreCreditUsed,
                sale.StoreCreditUsed > 0 ? "Refunded from voided sale" : sale.RefundOfSaleId != null ? "Voided return" : "Voided store credit purchase", sale.Id);
        }

        // A loyalty reward this sale earned goes too (2026-12-12 security review):
        // otherwise ring up, earn, void, repeat is free credit. Its steps are
        // un-paid so re-ringing the same books earns the reward once, not never.
        var reward = sale.CustomerId is int cid
            ? _db.StoreCreditTransactions.Where(t => t.SaleId == sale.Id && t.Reason.StartsWith("Loyalty reward")).Sum(t => t.Amount)
            : 0m;
        if (reward > 0)
        {
            _customers.AdjustStoreCredit(sale.CustomerId!.Value, -reward, "Loyalty reward taken back (voided sale)", sale.Id);
            // shortcut: steps are worked out from today's reward amount; wrong only if it changed since the sale.
            var perStep = new StoreSettingsService().Load().LoyaltyRewardDollars;
            var customer = _db.Customers.Find(sale.CustomerId!.Value);
            if (customer != null && perStep > 0)
            {
                customer.LoyaltyStepsPaid = Math.Max(0, customer.LoyaltyStepsPaid - (int)Math.Round(reward / perStep));
                _db.SaveChanges();
            }
        }
    }

    // --- Returns (2026-12-06) -------------------------------------------
    // A return is a new sale linked to the original (RefundOfSaleId) whose
    // lines have negative quantities. CompleteSale then does the rest the
    // same way it does for a sale: "stock -= quantity" puts the books back,
    // and the reports add the negative lines and tax, so revenue, tax and the
    // drawer's cash all go down by exactly the refund.

    // How many of each line of a sale can still be returned (line Id -> count).
    public Dictionary<int, int> GetReturnable(int saleId)
    {
        var sale = _db.Sales.Include(s => s.Lines).FirstOrDefault(s => s.Id == saleId);
        if (sale == null || sale.IsVoided) return new();
        var returned = ReturnedSoFar(saleId);
        // Only what was bought: an exchange's own returned (negative) lines aren't returnable.
        return sale.Lines.Where(l => l.Quantity > 0).ToDictionary(l => l.Id, l => l.Quantity - returned.GetValueOrDefault(l.Id));
    }

    private Dictionary<int, int> ReturnedSoFar(int saleId) =>
        _db.SaleLines.Where(l => l.Sale.RefundOfSaleId == saleId && !l.Sale.IsVoided && l.ReturnedFromLineId != null)
            .AsEnumerable()
            .GroupBy(l => l.ReturnedFromLineId!.Value)
            .ToDictionary(g => g.Key, g => -g.Sum(l => l.Quantity));

    // The return, worked out but not saved: shows the refund before it's done.
    // method is how the money goes back: "As paid" (the store-credit part back
    // as credit, the rest the way the sale was paid), "Cash", "Card",
    // "Store credit", or "Exchange" (nothing goes back: Checkout puts the
    // lines in the cart against the new items, see CurrentSaleContext).
    public Sale BuildReturn(int saleId, IReadOnlyDictionary<int, int> quantities, string method, decimal currentTaxRatePercent)
    {
        var original = _db.Sales
            .Include(s => s.Lines).ThenInclude(l => l.Cover).ThenInclude(c => c!.Issue).ThenInclude(i => i.Series)
            .Include(s => s.Lines).ThenInclude(l => l.Figure)
            .FirstOrDefault(s => s.Id == saleId)
            ?? throw new InvalidOperationException($"Sale {saleId} not found.");
        if (original.IsVoided) throw new InvalidOperationException("This sale was voided; there's nothing to return.");
        if (method is not ("As paid" or "Cash" or "Card" or "Store credit" or "Exchange")) throw new InvalidOperationException("Pick how the money goes back: cash, card or store credit.");
        if (method == "Store credit" && original.CustomerId == null)
            throw new InvalidOperationException("Store credit needs a customer, and this was a walk-in sale.");

        var returned = ReturnedSoFar(saleId);
        var refund = new Sale { CustomerId = original.CustomerId, RefundOfSaleId = original.Id, PaymentMethod = method, TaxExempt = original.TaxExempt };
        if (original.TaxExempt) currentTaxRatePercent = 0;   // no tax was charged, so none goes back
        var bought = original.Lines.Where(l => l.Quantity > 0).ToList();
        foreach (var line in bought)
        {
            var qty = quantities.GetValueOrDefault(line.Id);
            if (qty == 0) continue;
            var left = line.Quantity - returned.GetValueOrDefault(line.Id);
            if (qty < 0 || qty > left)
                throw new InvalidOperationException($"Only {left} of that item can still be returned.");
            refund.Lines.Add(new SaleLine
            {
                CoverId = line.CoverId, Cover = line.Cover, FigureId = line.FigureId, Figure = line.Figure,
                Description = line.Description, PriceEach = line.PriceEach, DiscountPercent = line.DiscountPercent, CostEach = line.CostEach,
                Quantity = -qty, ReturnedFromLineId = line.Id
            });
        }
        if (refund.Lines.Count == 0) throw new InvalidOperationException("Pick at least one item to return.");

        // Tax goes back at the rate the sale was charged. The last return of a
        // sale gives back whatever tax is left, so rounding never loses a cent.
        var originalSubtotal = SaleMath.Subtotal(bought);
        // shortcut: an exchange saved its tax net of what it took back, so its new items' own tax isn't known;
        // they get tax back at today's rate. Upgrade: save the tax on each line.
        var originalTax = bought.Count != original.Lines.Count ? SaleMath.Tax(originalSubtotal, currentTaxRatePercent)
            : original.Tax ?? SaleMath.Tax(originalSubtotal, currentTaxRatePercent);
        var taxBackSoFar = -_db.Sales.Where(r => r.RefundOfSaleId == saleId && !r.IsVoided).Select(r => r.Tax ?? 0).ToList().Sum();
        var returningEverythingLeft = bought.All(l => l.Quantity - returned.GetValueOrDefault(l.Id) == quantities.GetValueOrDefault(l.Id));
        var subtotal = SaleMath.Subtotal(refund.Lines);   // negative
        refund.Tax = returningEverythingLeft ? -(originalTax - taxBackSoFar)
            : originalSubtotal == 0 ? 0 : SaleMath.Cents(subtotal * originalTax / originalSubtotal);

        var total = subtotal + refund.Tax.Value;          // negative: money going back
        if (method == "As paid") BackAsPaid(original, refund, -total);
        if (method == "Cash") refund.CashAmount = total;
        if (method == "Store credit") refund.StoreCreditUsed = total;
        return refund;
    }

    // Store credit that paid for the sale goes back as credit first (so a
    // credit purchase can't be turned into cash); the rest goes back the way
    // the sale was paid - a split gives cash back up to its cash part, then card.
    // Earlier returns of the same sale have used up their share already.
    private void BackAsPaid(Sale original, Sale refund, decimal back)
    {
        if (original.PaymentMethod == null)
            throw new InvalidOperationException("This sale is from before payments were recorded: pick cash, card or store credit.");
        var earlier = _db.Sales.Where(r => r.RefundOfSaleId == original.Id && !r.IsVoided && !r.Lines.Any(l => l.Quantity > 0))
            .Select(r => new { r.StoreCreditUsed, r.CashAmount }).ToList();
        var credit = Math.Min(back, Math.Max(0, original.StoreCreditUsed + earlier.Sum(r => r.StoreCreditUsed)));
        var rest = back - credit;
        if (original.PaymentMethod == "Store credit") { credit += rest; rest = 0; }
        var cash = original.PaymentMethod switch
        {
            "Cash" => rest,
            "Split" => Math.Min(rest, Math.Max(0, original.CashAmount + earlier.Sum(r => r.CashAmount))),
            _ => 0
        };
        var card = rest - cash;
        refund.StoreCreditUsed = -credit;
        refund.CashAmount = -cash;
        refund.PaymentMethod = new[] { credit, cash, card }.Count(x => x > 0) > 1 ? "Split"
            : credit > 0 ? "Store credit" : cash > 0 ? "Cash" : "Card";
    }

    public Sale ReturnItems(int saleId, IReadOnlyDictionary<int, int> quantities, string method, decimal currentTaxRatePercent, string? servedBy = null)
    {
        if (method == "Exchange") throw new InvalidOperationException("An exchange is finished at Checkout.");
        var refund = BuildReturn(saleId, quantities, method, currentTaxRatePercent);
        refund.ServedBy = servedBy;
        CompleteSale(refund);
        return refund;
    }
}
