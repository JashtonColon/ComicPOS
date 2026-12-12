namespace ComicPos.Core.Services;

public class FocReportSubscriber
{
    public string CustomerName { get; set; } = "";
    public string PreferredCover { get; set; } = "A";
    public int Quantity { get; set; } = 1;

    // True if PreferredCover is actually one of the covers this specific
    // printing shipped with. False means the customer's standing
    // preference points at a cover that doesn't exist for this issue (a
    // stale pick from a prior arc's cover lineup, a typo that was never
    // caught, etc.) - worth a human look before ordering on autopilot.
    public bool CoverIsAvailable { get; set; } = true;
}

public class FocReportEntry
{
    public string SeriesName { get; set; } = "";
    public int StartYear { get; set; }
    public float IssueNumber { get; set; }
    public DateOnly? FocDate { get; set; }
    public List<FocReportSubscriber> Subscribers { get; set; } = new();

    // The actual cover letters this issue has on file (from Comic
    // Vine/ComicList/GCD/manual entry), so a buyer can tell "nobody's
    // pulling Cover C" from "there IS no Cover C for this one."
    public List<string> AvailableCoverLetters { get; set; } = new();

    // Suggested order per cover (2026-12-11): pulls + open holds + what the
    // series usually sells off the shelf. Holds also bring in special orders
    // for books nobody pulls.
    public List<CoverOrderLine> Order { get; set; } = new();

    // Total copies to buy, not just subscriber count - one customer
    // wanting 2 copies of the same cover is 2 units on the order, not 1.
    public int TotalQuantity => Order.Count > 0 ? Order.Sum(o => o.Total) : Subscribers.Sum(s => s.Quantity);
}

public class CoverOrderLine
{
    public string CoverLetter { get; set; } = "A";
    public int Pulls { get; set; }
    public int Holds { get; set; }
    public int Shelf { get; set; }
    public int Total => Pulls + Holds + Shelf;

    // "2 A (1 pull, 1 shelf)"
    public override string ToString()
    {
        var parts = new List<string>();
        if (Pulls > 0) parts.Add($"{Pulls} pull{(Pulls == 1 ? "" : "s")}");
        if (Holds > 0) parts.Add($"{Holds} hold{(Holds == 1 ? "" : "s")}");
        if (Shelf > 0) parts.Add($"{Shelf} shelf");
        return $"{Total}x {CoverLetter} ({string.Join(", ", parts)})";
    }
}

// A series whose recent issues are still sitting unclaimed on the shelf:
// the "order fewer next time" list.
public class ShelfLeftover
{
    public string SeriesName { get; set; } = "";
    public int StartYear { get; set; }
    public int IssuesLooked { get; set; }
    public int SoldOffShelf { get; set; }
    public int LeftOver { get; set; }
}

public interface IFocReportService
{
    // Issues someone pulls or holds, or that the series usually sells off the
    // shelf - a buy list, not a general release calendar.
    List<FocReportEntry> GetUpcomingFocReport(int daysAhead);

    // Issues out 30-120 days with copies still in stock that no open hold
    // claims, by series, most left over first.
    List<ShelfLeftover> GetShelfLeftovers();
}
