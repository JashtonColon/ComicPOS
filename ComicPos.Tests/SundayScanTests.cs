using ComicPos.Data;
using Xunit;

namespace ComicPos.Tests;

// The weekly New Books scan is due on Sundays (2026-12-20), not "7 days after the last one".
public class SundayScanTests
{
    // 2026-12-20 is a Sunday.
    private static readonly DateTime Sunday = new(2026, 12, 20, 10, 0, 0);

    [Fact]
    public void DueOncePerSundayWithCatchUp()
    {
        Assert.True(AutoFetchService.IsWeeklyCheckDue(null, Sunday));                          // never run
        Assert.True(AutoFetchService.IsWeeklyCheckDue(Sunday.AddDays(-1), Sunday));            // ran Saturday: Sunday still runs
        Assert.False(AutoFetchService.IsWeeklyCheckDue(Sunday.AddHours(-2), Sunday));          // already ran this Sunday morning
        Assert.False(AutoFetchService.IsWeeklyCheckDue(Sunday, Sunday.AddDays(3)));            // ran Sunday, it's Wednesday
        Assert.False(AutoFetchService.IsWeeklyCheckDue(Sunday, Sunday.AddDays(6)));            // ...and the next Saturday
        Assert.True(AutoFetchService.IsWeeklyCheckDue(Sunday, Sunday.AddDays(7)));             // the next Sunday
        Assert.True(AutoFetchService.IsWeeklyCheckDue(Sunday.AddDays(-2), Sunday.AddDays(1))); // closed Sunday: runs Monday's opening
        Assert.False(AutoFetchService.IsWeeklyCheckDue(Sunday.AddDays(1), Sunday.AddDays(4))); // ...and not again that week
    }
}
