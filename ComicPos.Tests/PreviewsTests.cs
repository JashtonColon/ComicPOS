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

    [Theory]
    [InlineData("INTERIOR ART FROM IMPERIAL #1")]
    [InlineData("AMAZING SPIDER-MAN: THE 8 DEATHS OF SPIDER-MAN TPB")]
    [InlineData("DISNEY WHAT IF? FANTASTIC FOUR HOMAGE VARIANT COVER FOR FANTASTIC FOUR #33 BY CHIARA DI FRANCIA")]
    public void IgnoresCaptionsAndTrades(string line) =>
        Assert.Empty(PrhPreviewsParser.ParsePages(new[] { (1, line) }));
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

    [Fact]
    public void RejectsAMonthAfterTheLaterIssue() =>
        Assert.False(AutoFetchService.FitsRun(Asm2025, 20, new DateOnly(2026, 5, 1)));
}
