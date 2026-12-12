using ComicPos.Core.Models;

namespace ComicPos.Core.Services;

public interface IPullListService
{
    List<PullListEntry> GetForCustomer(int customerId);

    // Every active customer pulling a given series, for staff sorting
    // stock into physical pull folders - who to put a copy aside for,
    // their preferred cover, how many copies, and any notes on the pull.
    List<PullListEntry> GetForSeries(int seriesId);

    // Idempotent: adding a series already on the customer's (active or
    // previously-removed) pull list updates the existing row in place
    // instead of creating a duplicate.
    PullListEntry AddToPullList(int customerId, int seriesId, string preferredCoverLetter, int quantity = 1, string? notes = null);

    // Changes an existing entry's cover/quantity/notes without touching
    // IsActive - for correcting a subscription (wrong cover, customer now
    // wants 2 copies) without a destructive remove-then-re-add round trip,
    // which used to lose the row's Id and any history tied to it.
    void UpdatePullListEntry(int entryId, string preferredCoverLetter, int quantity, string? notes);

    void RemoveFromPullList(int entryId);

    // Pull boxes (2026-12-11): per customer, the pulled books out in the last
    // 90 days they haven't bought yet, oldest wait first.
    List<PullBox> GetPullBoxes();

    // Auto-drop (2026-12-12): turns off pulls on series that went quiet and
    // turns them back on when a new issue is listed. Returns one line per change.
    List<string> AutoDropQuietSeries(DateTime now);

    // A customer's pulls the POS turned off by itself, for their pull list screen.
    List<PullListEntry> GetAutoDropped(int customerId);

    // Staff turning an auto-dropped pull back on; it then stays on through breaks.
    void KeepThroughBreaks(int entryId);
}

public class PullBox
{
    public Customer Customer { get; set; } = null!;
    public List<PullBoxBook> Books { get; set; } = new();
    public decimal Value => Books.Sum(b => b.Price * b.Quantity);
    public int OldestDays => Books.Count == 0 ? 0 : Books.Max(b => b.DaysWaiting);
    public DateTime? LastVisit { get; set; }
}

public class PullBoxBook
{
    public Cover Cover { get; set; } = null!;
    public int Quantity { get; set; } = 1;
    public decimal Price { get; set; }
    public int DaysWaiting { get; set; }
}
