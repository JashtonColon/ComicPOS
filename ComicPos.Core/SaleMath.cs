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

    // Tax on the whole sale, not per line, rounded once.
    public static decimal Tax(decimal subtotal, decimal taxRatePercent) => Cents(subtotal * taxRatePercent / 100);
}
