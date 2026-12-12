namespace ComicPos.Core.Models;

public class Customer
{
    public int Id { get; set; }

    public string Name { get; set; } = string.Empty;
    public string? Email { get; set; }
    public string? Phone { get; set; }

    public bool IsActive { get; set; } = true;

    // Standing discount (2026-12-04: "every time they check out a certain customer gets
    // 10 percent"). CheckoutService puts it on each line; a clerk can still change a line.
    public decimal DiscountPercent { get; set; }

    // A reseller or nonprofit that doesn't pay sales tax (2026-12-12). The
    // state wants their resale/exemption certificate on file for every
    // untaxed sale, so the number is kept with them.
    public bool TaxExempt { get; set; }
    public string? TaxExemptCertificate { get; set; }

    // Loyalty steps already rewarded (CheckoutService.AwardLoyalty), so a
    // return then re-buy can't earn the same step twice.
    public int LoyaltyStepsPaid { get; set; }

    public List<PullListEntry> PullListEntries { get; set; } = new();

    // This customer's store-credit ledger - see StoreCreditTransaction
    // for why the balance itself is never a column here. Loaded only
    // when a caller actually Includes it; ICustomerService.
    // GetStoreCreditBalance queries StoreCreditTransactions directly
    // rather than relying on this being populated.
    public List<StoreCreditTransaction> StoreCreditTransactions { get; set; } = new();
}