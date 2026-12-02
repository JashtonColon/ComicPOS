using ComicPos.Data;
using ComicPos.Importers;
using Xunit;

namespace ComicPos.Tests;

public class PrhPreviewsParserTests
{
    // Text shaped like a real page of the June 2025 Marvel Previews PDF.
    private const string Page = """
        GWENPOOL #2 (OF 5)
        CAVAN SCOTT (W) • STEFANO NESI (A) • COVER BY CHAD HARDIN
        GWENPOOL VARIANT COVER BY LEIRIX
        Gwenpool faces her deadly doppelganger as New York burns.
        32 PGS./RATED T+ …$4.99
        """;

    [Fact]
    public void ReadsHeaderCreditsCoverAndPrice()
    {
        var e = Assert.Single(PrhPreviewsParser.ParsePages(new[] { (38, Page) }));
        Assert.Equal("GWENPOOL", e.SeriesName);
        Assert.Equal(2f, e.IssueNumber);
        Assert.Equal(5, e.OfCount);
        Assert.Equal("CAVAN SCOTT", e.Writers);
        Assert.Equal("STEFANO NESI", e.Artists);
        Assert.Equal("CHAD HARDIN", e.CoverArtist);
        Assert.Equal(4.99m, e.Price);
        Assert.Contains("doppelganger", e.Description);
    }

    // Text shaped like a Dark Horse PDF page: the barcode and on-sale day are printed.
    private const string DarkHorsePage = """
        THE ADVENTURES
        OF LUMEN N. #2
        32pgs • $4.99 • Oct 15, 2025
        UPC: 76156801438900211
        James Robinson (W) Phil Hester (A) (Cover A) Marc
        The adventure truly begins for young Lumen, now that she’s learned
        """;

    [Fact]
    public void ReadsAPrintedBarcodeWithItsDayPriceAndTitle()
    {
        var l = Assert.Single(PrhPreviewsParser.ParseUpcListings(new[] { (13, DarkHorsePage) }));
        Assert.Equal("76156801438900211", l.Upc);
        Assert.Equal("THE ADVENTURES OF LUMEN N.", l.Title);
        Assert.Equal(new DateOnly(2025, 10, 15), l.ShipDate);
        Assert.True(l.ExactDay);
        Assert.Equal(4.99m, l.Price);
        Assert.Equal("James Robinson", l.Writers);
    }

    [Fact]
    public void ReadsAMonthOnlyDate() // IDW prints "32 Pages • $4.99 • OCTOBER 2025"
    {
        var l = Assert.Single(PrhPreviewsParser.ParseUpcListings(new[] { (3, "SHREDDER #2\n32 Pages • $4.99 • OCTOBER 2025\nUPC 82771403435600211") }));
        Assert.Equal(new DateOnly(2025, 10, 1), l.ShipDate);
        Assert.False(l.ExactDay);
    }

    [Theory]
    [InlineData("32 PGS./RATED T …$3.99 ORDER USING UPC 75960609600802111 STAR WARS: CRIMSON REIGN", "STAR WARS: CRIMSON REIGN")]
    [InlineData("32 PAGES • $4.99 • DECEMBER 2025 UPC 73238818144500411 VALIANT BEYOND: THE X-O MANOWAR", "VALIANT BEYOND: THE X-O MANOWAR")]
    [InlineData("AGENT CUPCAKE TP", "AGENT CUPCAKE TP")]
    public void CleansInfoLineTextOutOfATitle(string raw, string clean) =>
        Assert.Equal(clean, PrhPreviewsParser.CleanTitle(raw));

    [Theory]
    [InlineData("INTERIOR ART FROM IMPERIAL #1")]
    [InlineData("AMAZING SPIDER-MAN: THE 8 DEATHS OF SPIDER-MAN TPB")]
    [InlineData("DISNEY WHAT IF? FANTASTIC FOUR HOMAGE VARIANT COVER FOR FANTASTIC FOUR #33 BY CHIARA DI FRANCIA")]
    public void IgnoresCaptionsAndTrades(string line) =>
        Assert.Empty(PrhPreviewsParser.ParsePages(new[] { (1, line) }));
}

public class PreviewsRunGroupingTests
{
    private static (PreviewsEntry, int, DateOnly, string) L(string name, float n, int y, int m, decimal? price = 3.99m) =>
        (new PreviewsEntry(name, n, null, 1, null, null, null, price, null), 1, new DateOnly(y, m, 1), "Marvel");

    [Fact]
    public void AnEarlyTeaserDoesNotDateTheIssue()
    {
        // MAGIK #1 is teased (with a price) in 2024-06, solicited for 2025-01; #2 ships 2025-02.
        var run = Assert.Single(AutoFetchService.GroupIntoRuns(new() { L("MAGIK", 1, 2024, 6), L("MAGIK", 1, 2025, 1), L("MAGIK", 2, 2025, 2) }));
        Assert.Equal(new DateOnly(2025, 1, 1), run.Items.Single(i => i.Entry.IssueNumber == 1).Month);
    }

    [Fact]
    public void ARestartedNumberingIsANewRun() =>
        Assert.Equal(2, AutoFetchService.GroupIntoRuns(new() { L("X-FORCE", 49, 2024, 1), L("X-FORCE", 50, 2024, 2), L("X-FORCE", 1, 2024, 7) }).Count);
}

public class PreviewsGcdCandidateTests
{
    private static AutoFetchService.PreviewsCandidate C(float n, int y, int m) =>
        new(0, "MAGIK", 2025, new PreviewsEntry("MAGIK", n, null, 1, null, null, null, 3.99m, null), 1, new DateOnly(y, m, 1), "759606123456", "Marvel");

    [Fact]
    public void AFarTeaserRunDoesNotDateTheIssue()
    {
        // #1 teased 2024-03 (its own run) and solicited 2025-01; both get the same GCD barcode.
        var kept = AutoFetchService.OnePerIssue(new() { C(1, 2024, 3), C(1, 2025, 1), C(2, 2025, 2) });
        Assert.Equal(2, kept.Count);
        Assert.Equal(new DateOnly(2025, 1, 1), kept.Single(c => c.Entry.IssueNumber == 1).Release);
    }

    [Fact]
    public void ALaterRelistingDoesNotDateTheIssue()
    {
        // YFNS #1 solicited 2024-12, listed again 2025-09; #2 ships 2025-01.
        var kept = AutoFetchService.OnePerIssue(new() { C(1, 2024, 12), C(1, 2025, 9), C(2, 2025, 1) });
        Assert.Equal(new DateOnly(2024, 12, 1), kept.Single(c => c.Entry.IssueNumber == 1).Release);
    }
}

public class GcdDumpTests
{
    private static DateOnly M(int y, int m) => new(y, m, 1);
    private static readonly GcdDump Dump = GcdDump.From(new()
    {
        new("Magik", 2025, "759606210343", new() { [1] = M(2025, 1), [2] = M(2025, 2), [3] = null }),
        new("Magik", 2023, "759606999999", new() { [5] = null }),
        new("Magik", 1983, "071486022337", new() { [1] = M(1983, 11) }),
        new("Deadpool", 2023, "759606200894", new() { [1] = M(2022, 11), [2] = M(2022, 12) }),
    });

    [Fact]
    public void FindsTheRunThatBeganInTheWindow() =>
        Assert.Equal("759606210343", Dump.Find("MAGIK", 2024, 2026, 1, M(2025, 1))?.Upc12);

    [Fact]
    public void PrefersTheRunThatHasThisIssuesBarcode() =>
        Assert.Equal("759606999999", Dump.Find("MAGIK", 2022, 2026, 5, M(2023, 9))?.Upc12);

    [Fact]
    public void NothingOutsideTheWindow() =>
        Assert.Null(Dump.Find("MAGIK", 1990, 2020, 1, M(2025, 1)));

    // The live bug: 2024 DEADPOOL listings took the 2022 run's barcode
    // because GCD has no barcodes for the 2024 volume.
    [Fact]
    public void NotARunThatWasOnSaleAtAnotherTime() =>
        Assert.Null(Dump.Find("DEADPOOL", 2023, 2024, 1, M(2024, 4)));

    [Theory]
    [InlineData("4.99 USD", "4.99")]
    [InlineData("6.49 CAD; 4.99 USD", "4.99")]
    [InlineData("3.99 GBP", null)]
    [InlineData(null, null)]
    public void ReadsTheUsPrice(string? gcd, string? price) =>
        Assert.Equal(price == null ? null : decimal.Parse(price, System.Globalization.CultureInfo.InvariantCulture), GcdDump.Price(gcd));

    [Theory]
    [InlineData("2022-11-02", "2022-11-02")]
    [InlineData("2022-11-00", "2022-11-02")] // month only: its first Wednesday
    [InlineData("2022-11", "2022-11-02")]
    [InlineData("", null)]
    public void ReadsAnOnSaleDate(string gcd, string? day) =>
        Assert.Equal(day == null ? null : DateOnly.Parse(day), GcdDump.Day(gcd));

    [Fact]
    public void ANeighboursDateCountsWhenTheIssueHasNone() =>
        Assert.Equal("759606210343", Dump.Find("MAGIK", 2024, 2026, 3, M(2025, 3))?.Upc12);
}

public class PreviewsRunFitTests
{
    // ASM (2025): #23 shipped 2026-03. Its #5 is in the 2025-06 PDF.
    private static readonly Dictionary<float, DateOnly> Asm2025 = new() { [23] = new(2026, 3, 4), [24] = new(2026, 3, 18) };

    [Fact]
    public void AcceptsAnIssueThatFitsTheRun() =>
        Assert.True(AutoFetchService.FitsRun(Asm2025, 5, new DateOnly(2025, 6, 1)));

    [Fact]
    public void RejectsAnOlderVolumesIssueOfTheSameNumber() =>
        // A 2022 "AMAZING SPIDER-MAN #5" is 45 months before #23 - too far for an 18-issue gap.
        Assert.False(AutoFetchService.FitsRun(Asm2025, 5, new DateOnly(2022, 6, 1)));

    // The live bug: ASM (2025) also holds legacy #1000+, and a 2023 "ASM #37"
    // (the 2022 volume) was measured against #1000 and accepted.
    [Fact]
    public void IgnoresAFarAwayLegacyNumberAsTheNeighbour()
    {
        var withLegacy = new Dictionary<float, DateOnly>(Asm2025) { [35] = new(2026, 9, 2), [1000] = new(2026, 10, 7) };
        Assert.False(AutoFetchService.FitsRun(withLegacy, 37, new DateOnly(2023, 11, 1)));
        Assert.True(AutoFetchService.FitsRun(withLegacy, 5, new DateOnly(2025, 6, 1)));
    }

    [Fact]
    public void RejectsTooManyIssuesInTooFewMonths() =>
        // 22 issues can't come out in the month before #23.
        Assert.False(AutoFetchService.FitsRun(Asm2025, 1, new DateOnly(2026, 2, 1)));

    [Fact]
    public void RejectsAMonthAfterTheLaterIssue() =>
        Assert.False(AutoFetchService.FitsRun(Asm2025, 20, new DateOnly(2026, 5, 1)));
}
