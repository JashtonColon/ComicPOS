using ComicPos.Core.Models;

namespace ComicPos.Core.Services;

public interface IIssueHoldService
{
    IssueHold CreateHold(int customerId, int issueId, string coverLetter, int quantity = 1, string? notes = null);

    // A hold on anything typed in, not a catalog book (no cover, no stock to check).
    IssueHold CreateCustomHold(int customerId, string item, int quantity = 1, string? notes = null);

    // Every outstanding (not yet fulfilled or cancelled) hold on a given
    // issue - for a "who's holding this exact issue" view, same spirit as
    // IPullListService.GetForSeries but at the single-issue level.
    List<IssueHold> GetOutstandingForIssue(int issueId);

    // A customer's own hold history - outstanding and past - so a
    // customer's detail screen can show what they've got waiting for
    // them without needing to dig through every issue individually.
    List<IssueHold> GetForCustomer(int customerId);

    // Every outstanding hold in the store, for the Holds page - the one
    // place to look when a shipment comes in. Includes each issue's
    // Covers so the page can tell which held books are on the shelf.
    List<IssueHold> GetAllOutstanding();

    // For each outstanding hold on the same books as these: how many copies
    // on the shelf are really its own, keyed by hold Id. Copies go first to
    // pull-list subscribers who haven't bought theirs yet, then to holds,
    // oldest first. Fewer than the hold's Quantity means "spoken for".
    Dictionary<int, int> ShelfCopiesFor(IEnumerable<IssueHold> holds);

    void FulfillHold(int holdId);

    // Marks a hold as ordered from the distributor (true) or takes that
    // back (false) - a special order the store placed just for this customer.
    void SetOrdered(int holdId, bool ordered);

    // Changes a hold's note any time after it was made (e.g. "ordered in
    // the 20% off sale - honor sale price"). Blank clears it.
    void SetNotes(int holdId, string? notes);

    // Notes money paid toward this hold; the money itself is the customer's
    // store credit (CheckoutService.SellStoreCredit).
    void RecordDeposit(int holdId, decimal amount);
    void CancelHold(int holdId);
}
