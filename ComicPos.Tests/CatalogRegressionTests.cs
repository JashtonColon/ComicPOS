using System.IO.Compression;
using ComicPos.Core;
using ComicPos.Core.Models;
using ComicPos.Data;
using Xunit;

// Regression tests for the 2026-12-01 catalog fixes. Pure logic only - no
// database, no network - so they're safe to run any time with `dotnet test`.
public class CoverLabelTests
{
    [Theory]
    [InlineData("2nd Printing", 2)]
    [InlineData("Second Printing", 2)]
    [InlineData("(Jones) (4th & Final Printing)", 4)]
    [InlineData("3RD PTG", 3)]
    [InlineData("Twelfth Printing", 12)]
    [InlineData("DIKE RUAN 2ND PRINTING VARIANT", 2)]
    [InlineData("New Printing", 0)]
    [InlineData("(2025 REPRINT) (MR) (NET)", 0)]
    [InlineData("1st Printing", 1)]
    [InlineData("JIM LEE FOIL VAR", 1)]
    [InlineData("INC 1:25 SAOWEE CARD STOCK VAR", 1)]
    [InlineData(null, 1)]
    public void Printing_comes_only_from_the_source_text(string? label, int expected) =>
        Assert.Equal(expected, CoverLabel.PrintingOf(label));

    [Fact]
    public void A_reprint_says_Reprint_not_a_variant_letter() =>
        Assert.Equal("Reprint #3", CoverLabel.Of(new Cover { CoverLetter = "T", CoverArtist = "Third Printing" }));

    [Fact]
    public void A_real_variant_keeps_its_letter() =>
        Assert.Equal("Cover T", CoverLabel.Of(new Cover { CoverLetter = "T", CoverArtist = "DAN MORA FOIL VAR" }));

    [Fact]
    public void Reprints_sort_after_first_printing_covers()
    {
        var covers = new[]
        {
            new Cover { CoverLetter = "C", CoverArtist = "2nd Printing" },
            new Cover { CoverLetter = "B", CoverArtist = "Foil Var" },
            new Cover { CoverLetter = "A" },
        };
        Assert.Equal(new[] { "A", "B", "C" }, CoverLabel.Ordered(covers).Select(c => c.CoverLetter));
    }
}

public class DistributorArchiveTests
{
    private static byte[] Xlsx(string coreXml, string imageName, string sheet = "<sheet>ABSOLUTE BATMAN #1</sheet>")
    {
        using var ms = new MemoryStream();
        using (var zip = new ZipArchive(ms, ZipArchiveMode.Create, leaveOpen: true))
        {
            void Add(string name, string text)
            {
                using var w = new StreamWriter(zip.CreateEntry(name).Open());
                w.Write(text);
            }
            Add("docProps/core.xml", coreXml);
            Add("xl/worksheets/sheet1.xml", sheet);
            Add($"xl/media/{imageName}", "jpeg-bytes");
            Add("xl/drawings/_rels/drawing1.xml.rels", $"<rel target='{imageName}'/>");
        }
        return ms.ToArray();
    }

    [Fact]
    public void Same_content_redownloaded_has_the_same_checksum() =>
        // Lunar regenerates timestamps and image names on every download.
        Assert.Equal(
            DistributorArchive.Sha256Of(Xlsx("<modified>10:00</modified>", "image1.jpg")),
            DistributorArchive.Sha256Of(Xlsx("<modified>10:05</modified>", "image9.jpg")));

    [Fact]
    public void Changed_content_has_a_different_checksum() =>
        // An updated solicitation (a new row, a changed date) must be archived as a new version.
        Assert.NotEqual(
            DistributorArchive.Sha256Of(Xlsx("<m/>", "image1.jpg")),
            DistributorArchive.Sha256Of(Xlsx("<m/>", "image1.jpg", "<sheet>ABSOLUTE BATMAN #2</sheet>")));

    [Theory]
    [InlineData("BATMAN / SUPERMAN: WORLD'S FINEST", "BATMAN SUPERMAN WORLD'S FINEST")]
    [InlineData("CON", "_CON")]
    [InlineData("What If...?", "What If")]
    [InlineData("   ", "Untitled")]
    public void Series_folder_names_are_safe_on_Windows(string name, string expected) =>
        Assert.Equal(expected, DistributorArchive.SafeName(name));

    [Fact]
    public void Old_periods_are_settled_current_ones_are_not()
    {
        Assert.True(DistributorArchive.IsSettled("catalog", "2021-06"));
        Assert.True(DistributorArchive.IsSettled("release", "2021-06-02"));
        Assert.False(DistributorArchive.IsSettled("catalog", DateTime.Today.ToString("yyyy-MM")));
        Assert.False(DistributorArchive.IsSettled("release", DateTime.Today.AddDays(14).ToString("yyyy-MM-dd")));
    }
}

public class ImageDimensionReaderTests
{
    [Fact]
    public void Reads_an_ordinary_JFIF_jpeg()
    {
        // SOI, APP0/JFIF (len 16), SOF0 with height 1440 / width 948.
        var jpeg = new byte[]
        {
            0xFF, 0xD8,
            0xFF, 0xE0, 0x00, 0x10, (byte)'J', (byte)'F', (byte)'I', (byte)'F', 0x00, 1, 1, 0, 0, 1, 0, 1, 0, 0,
            0xFF, 0xC0, 0x00, 0x11, 0x08, 0x05, 0xA0, 0x03, 0xB4, 0x03, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0
        };
        var d = ImageDimensionReader.TryReadDimensions(new MemoryStream(jpeg));
        Assert.Equal(948, d?.Width);
        Assert.Equal(1440, d?.Height);
    }
}

public class CoverLetterCodeTests
{
    [Theory]
    [InlineData("A", true)]
    [InlineData("AA", true)]
    [InlineData("V2", true)]
    [InlineData("RI (10)", false)]
    [InlineData("TONY PARKER", false)]
    [InlineData("COVER B GLEB MELNIKOV CONNECTING", false)]
    public void Variant_names_are_not_cover_letters(string letter, bool expected) =>
        Assert.Equal(expected, AutoFetchService.IsCoverLetterCode(letter));
}
