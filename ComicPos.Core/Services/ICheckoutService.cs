using ComicPos.Core.Models;

namespace ComicPos.Core.Services;

public interface ICheckoutService
{
    // Starts a new, empty sale (not yet saved). customerId is optional,
    // matching Sale.CustomerId being int?.
    Sale StartSale(int? customerId = null);

    // Looks up the barcode, adds a line to the sale (or increases Quantity
    // if that cover is already in the cart). Returns false if the barcode
    // doesn't match any cover, so the caller (the checkout screen) can show
    // "not found" instead of crashing.
    bool ScanItem(Sale sale, string barcode, int quantity = 1);

    // Attaches the sale to a customer (null = walk-in) and applies their
    // standing Customer.DiscountPercent to the lines.
    void SetCustomer(Sale sale, int? customerId);

    // Decrements stock for every line, then saves everything in one
    // transaction (per the SaveChanges discussion above).
    void CompleteSale(Sale sale);

    // Redeems up to `amount` of this sale's customer's store credit
    // balance toward it. Throws if the sale has no customer attached
    // (store credit is always tied to a specific customer's own ledger),
    // if amount is negative, or if amount exceeds that customer's
    // current balance - does NOT silently clamp down to the balance, so
    // a caller's UI can't accidentally apply less than what it told the
    // person it was applying. Does NOT check against the sale's own
    // total either (CheckoutService has no concept of tax at all - see
    // Checkout.razor's own GetTaxRate) - a caller that wants "never
    // apply more than what's owed" enforces that itself before calling
    // this, using whatever total it already computed. Only sets
    // sale.StoreCreditUsed on the in-memory sale; the actual ledger
    // debit is written by CompleteSale once the sale (and its real Id)
    // actually exist.
    void ApplyStoreCredit(Sale sale, decimal amount);

    // The customer has a tax-exempt certificate on file: charge no sales tax.
    bool IsTaxExempt(int? customerId);


    List<string> GetLowStockWarnings(Sale sale);

    // An item with no barcode, at any price (see CheckoutService).
    void AddMiscItem(Sale sale, string description, decimal price, int quantity = 1);

    // Returns: see CheckoutService. Quantities are by the original sale's line Id.
    Dictionary<int, int> GetReturnable(int saleId);
    Sale BuildReturn(int saleId, IReadOnlyDictionary<int, int> quantities, string method, decimal currentTaxRatePercent);
    Sale ReturnItems(int saleId, IReadOnlyDictionary<int, int> quantities, string method, decimal currentTaxRatePercent, string? servedBy = null);

    // Restores stock for every line and marks the sale voided. Throws if
    // the sale is already voided, so it can't be "un-voided" by accident
    // or double-restock the same stock twice.
    void VoidSale(int saleId);

    // The customer pays money that becomes their store credit (a hold deposit,
    // a gift card): a sale with no items, so the drawer and End of Day see the
    // cash or card, but it isn't revenue until the credit is spent on books.
    // Loyalty: store credit for every `everyDollars` the customer has now spent
    // in total (books after discounts, before tax). Returns what was given.
    decimal AwardLoyalty(Sale sale, decimal everyDollars, decimal rewardDollars, DateTime countFrom);

    // forHoldId: it's a deposit on that hold (voiding the sale takes it off the hold).
    Sale SellStoreCredit(int customerId, decimal amount, string paymentMethod, string reason, string? servedBy = null, int? forHoldId = null);
}