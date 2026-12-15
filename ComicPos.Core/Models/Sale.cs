namespace ComicPos.Core.Models;

public class Sale
{
    public int Id { get; set; }

    public DateTime SoldAt { get; set; } = DateTime.Now;

    public int? CustomerId { get; set; }
    public Customer? Customer { get; set; }

    public bool IsVoided { get; set; } = false;

    // Store credit redeemed against this sale's total (0 = none used).
    // The actual ledger entry debiting the customer's balance lives in
    // StoreCreditTransaction (SaleId pointing back here) - this field is
    // just this sale's own record of how much of its total that covered,
    // so the receipt and VoidSale's refund-on-void logic don't need to
    // go searching the ledger for it.
    public decimal StoreCreditUsed { get; set; }

    // How it was paid (2026-12-04): "Cash", "Card", "Split" or "Store credit"
    // (credit covered it all). Null on sales made before this was recorded.
    public string? PaymentMethod { get; set; }

    // Cash that stayed in the drawer: the amount due on a cash sale (change
    // went back out), the cash part of a split. What End of Day expects.
    public decimal CashAmount { get; set; }

    // Tax as charged, so reports don't recalculate old sales at today's rate.
    // Null on sales from before it was saved.
    public decimal? Tax { get; set; }

    // Sold with no tax to a tax-exempt customer (2026-12-12). Frozen on the
    // sale: the sales tax return reports exempt sales on their own line, and
    // a return of this sale gives no tax back.
    public bool TaxExempt { get; set; }

    // A return (2026-12-06) is its own sale pointing back at the original:
    // negative quantities, so stock, revenue, tax and cash all go back by
    // themselves. PaymentMethod is how the money went back; a refund to
    // store credit has a negative StoreCreditUsed (credit given).
    public int? RefundOfSaleId { get; set; }

    // The worker who rang it up, by name as it was then (a receipt reprint
    // should still say who, even after a rename). Null before 2026-12-06.
    public string? ServedBy { get; set; }

    // A hold deposit (2026-12-15): the hold it was paid toward, so voiding this
    // sale also takes the amount off IssueHold.DepositAmount.
    public int? DepositForHoldId { get; set; }

    public List<SaleLine> Lines { get; set; } = new();
}