using ComicPos.Core.Models;

namespace ComicPos.Core;

// The one place a sale's money is worked out (2026-12-06). It used to be
// copied into the checkout page, the receipt and the reports, and nothing
// was rounded: tax came out like $0.27431, so the screen showed $4.26 while
// the register wanted $4.26431, and refused exactly $4.26 in cash.
// Every amount here is rounded to the cent the way a till does it
// (half a cent rounds up), so what's shown is exactly what's charged.
public static class SaleMath
{
    public static decimal Cents(decimal amount) => Math.Round(amount, 2, MidpointRounding.AwayFromZero);

    public static decimal LineTotal(SaleLine l) => Cents(l.PriceEach * l.Quantity * (1 - l.DiscountPercent / 100));

    public static decimal Subtotal(IEnumerable<SaleLine> lines) => lines.Sum(LineTotal);

    // Is the sale day on? Dates only; both ends count; any kind with a % turns it on.
    public static bool SaleOn(StoreSettings s, DateTime now) =>
        (s.SalePercent > 0 || s.SaleTradePercent > 0 || s.SaleBinPercent > 0 || s.SaleLoosePercent > 0)
        && s.SaleFrom is DateTime from && s.SaleTo is DateTime to
        && now.Date >= from.Date && now.Date <= to.Date;

    // The discount a comic gets by itself (2026-12-20: the sale % by kind):
    // a bin book the bigger of the everyday bin % and the sale's bin %; a trade
    // the sale's trade %; any other single (front bin) the sale's main %.
    // Discounts never stack; checkout also weighs the customer's own.
    public static decimal ItemDiscount(Cover c, StoreSettings s, DateTime now)
    {
        var sale = SaleOn(s, now);
        var pct = c.InBin ? Math.Max(s.BinDiscountPercent, sale ? s.SaleBinPercent ?? s.SalePercent : 0)
            : !sale ? 0
            : c.Issue?.Type == IssueType.CollectedEdition ? s.SaleTradePercent ?? s.SalePercent
            : s.SalePercent;
        return Math.Clamp(pct, 0, 100);
    }

    // The starting pick for the sale's quick items, until Settings ticks its own.
    public static bool IsLooseBackIssue(string? name) =>
        name != null && (name.Contains("back issue", StringComparison.OrdinalIgnoreCase) || name.Contains("comic", StringComparison.OrdinalIgnoreCase));

    public static bool QuickItemOnSale(string? name, StoreSettings s) =>
        s.SaleQuickItems is { } picked ? picked.Contains(name ?? "", StringComparer.OrdinalIgnoreCase) : IsLooseBackIssue(name);

    // The discount any cart line gets by itself: a comic as above, a loose back
    // issue the sale's loose %, anything else (figures, snacks) none.
    public static decimal LineDiscount(SaleLine l, StoreSettings s, DateTime now) =>
        l.Cover != null ? ItemDiscount(l.Cover, s, now)
        : l.FigureId == null && l.Figure == null && SaleOn(s, now) && QuickItemOnSale(l.Description, s) ? Math.Clamp(s.SaleLoosePercent, 0, 100)
        : 0;

    // Tax on the whole sale, not per line, rounded once.
    public static decimal Tax(decimal subtotal, decimal taxRatePercent) => Cents(subtotal * taxRatePercent / 100);
}
