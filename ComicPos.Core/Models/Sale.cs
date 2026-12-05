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

    public List<SaleLine> Lines { get; set; } = new();
}