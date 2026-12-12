namespace ComicPos.Core.Models;

public class SaleLine
{
    public int Id { get; set; }

    public int SaleId { get; set; }
    public Sale Sale { get; set; } = null!;

    // Exactly one of these: a comic cover, or a figure (2026-12-05). Sales
    // from before figures existed all have a cover.
    public int? CoverId { get; set; }
    public Cover? Cover { get; set; }
    public int? FigureId { get; set; }
    public Figure? Figure { get; set; }

    // Neither (2026-12-06): a misc item rung up by name and price - a back
    // issue, bags & boards, a snack - with no inventory behind it.
    public string? Description { get; set; }

    // On a return, the line of the original sale this gives back (its
    // Quantity here is negative), so it can't be returned twice.
    public int? ReturnedFromLineId { get; set; }

    public int Quantity { get; set; } = 1;
    public decimal PriceEach { get; set; }
    // What one copy cost the store, saved when sold (CheckoutService.CompleteSale),
    // so a later cost change never rewrites last year's profit. Null = no cost
    // was typed in then: reports estimate it (CostMath).
    public decimal? CostEach { get; set; }
    public decimal DiscountPercent { get; set; }
}