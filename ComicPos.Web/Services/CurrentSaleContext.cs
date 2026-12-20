using ComicPos.Core.Models;

namespace ComicPos.Web.Services;

// Keeps the in-progress Checkout sale alive across page navigation within
// the same browser tab (added 2026-11-24 - "when im starting a checkout
// then go to antoehr page then go back to checkout i want to have the
// checkout and eerything there be saved"). Checkout.razor's own @code
// fields (_sale, _cashTendered, etc.) are PAGE-COMPONENT-scoped, not
// circuit-scoped - Blazor's router creates a brand-new instance of the
// page component (and re-runs OnInitialized) on every navigation TO it,
// even within the same still-connected circuit, which is what wiped the
// in-progress sale every time the clerk stepped away to another page and
// came back. This service is Scoped - one instance per circuit, same
// lifetime as CurrentWorkerContext and ComicDbContext itself (see
// Program.cs) - so it survives exactly as long as the browser tab's
// SignalR connection does, independent of which page is currently
// showing. The in-memory Sale object itself (and the Cover/Issue/Series
// entities its lines reference) stay perfectly valid the whole time too,
// since nothing about navigating between pages disposes or recycles the
// circuit's own DbContext - only a real circuit teardown (tab closed,
// reloaded, or disconnected) would do that, which is a fresh start
// either way.
//
// Only the Sale itself plus the couple of fields genuinely needed to
// resume editing it are kept here - everything else Checkout.razor has
// (the barcode scan box, scan errors, customer search results, the
// low-stock/prior-purchase confirmation popups, the just-completed
// receipt) is transient UI state that's fine - arguably better - to
// reset on a fresh visit to the page rather than resurrected stale.
public class CurrentSaleContext : IDisposable
{
    // Every open tab's cart (2026-12-20), so the Sunday auto-update can wait
    // until nobody is mid-sale: a restart would lose the cart and parked sales.
    private static readonly System.Collections.Concurrent.ConcurrentDictionary<CurrentSaleContext, byte> Live = new();
    public CurrentSaleContext() => Live[this] = 0;
    public void Dispose() => Live.TryRemove(this, out _); // the tab closed
    public static bool AnyCartInProgress => Live.Keys.Any(c => c.Sale?.Lines.Count > 0 || c.Parked.Count > 0);

    public Sale? Sale { get; private set; }
    public string? SelectedCustomerName { get; private set; }
    public string CashTendered { get; set; } = "";
    public string StoreCreditToApplyInput { get; set; } = "";

    // Exchange (2026-12-06): Receipts hands over what's coming back (receipt
    // and quantities); Checkout puts those items in the cart as negative lines
    // and keeps the tax they give back here, since it was charged at the old
    // sale's rate rather than today's.
    public (int SaleId, Dictionary<int, int> Quantities)? PendingExchange { get; set; }
    public decimal ExchangeTax { get; set; }

    // Parked sales (2026-12-15): a cart set aside ("I forgot my wallet in the
    // car") so the next customer can be rung up, then picked back up.
    // shortcut: kept in this tab's memory like the cart itself, so closing or
    // reloading the tab loses them; save them to the database if that bites.
    public List<ParkedSale> Parked { get; } = new();

    public void SetSale(Sale sale, string? selectedCustomerName)
    {
        Sale = sale;
        SelectedCustomerName = selectedCustomerName;
    }

    public void SetCustomer(string? selectedCustomerName) => SelectedCustomerName = selectedCustomerName;

    // Called once a sale actually completes - clears everything so the
    // NEXT visit to Checkout starts a genuinely new sale instead of
    // resuming the one that just finished.
    public void Clear()
    {
        Sale = null;
        SelectedCustomerName = null;
        CashTendered = "";
        StoreCreditToApplyInput = "";
        PendingExchange = null;
        ExchangeTax = 0;
    }
}

public record ParkedSale(Sale Sale, string? CustomerName, DateTime ParkedAt);

