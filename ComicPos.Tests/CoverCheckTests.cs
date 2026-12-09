using ComicPos.Core.Models;
using ComicPos.Data;
using Xunit;

namespace ComicPos.Tests;

// 2026-12-08: the one "is this cover missing?" rule the sync rechecks by.
[Collection("DataDir")]
public class CoverCheckTests
{
    [Fact]
    public void MissingWhenNoPictureGoneOrMainCoverHasNoTitleYet()
    {
        var dir = Path.Combine(Path.GetTempPath(), "comicpos-test-" + Guid.NewGuid().ToString("N"));
        Environment.SetEnvironmentVariable("COMICPOS_DATA_DIR", dir);
        try
        {
            Directory.CreateDirectory(dir);
            Assert.Equal("no picture", CoverCheck.WhyMissing(new Cover { CoverLetter = "A" }));
            Assert.Equal("picture file is gone", CoverCheck.WhyMissing(new Cover { CoverLetter = "A", CoverImagePath = Path.Combine(dir, "nope.jpg") }));

            var art = Path.Combine(dir, "art.jpg");
            File.WriteAllBytes(art, Guid.NewGuid().ToByteArray());
            var hash = CoverCheck.Hash(File.ReadAllBytes(art));
            Assert.Null(CoverCheck.WhyMissing(new Cover { CoverLetter = "A", CoverImagePath = art })); // not read yet: not missing

            CoverCheck.RememberTextCheck(hash, false);
            Assert.Equal("no title text found", CoverCheck.WhyMissing(new Cover { CoverLetter = "A", CoverImagePath = art }));
            Assert.Null(CoverCheck.WhyMissing(new Cover { CoverLetter = "B", CoverImagePath = art })); // variants may be textless on purpose

            CoverCheck.RememberTextCheck(hash, true);
            Assert.Null(CoverCheck.WhyMissing(new Cover { CoverLetter = "A", CoverImagePath = art }));
        }
        finally
        {
            Environment.SetEnvironmentVariable("COMICPOS_DATA_DIR", null);
            try { Directory.Delete(dir, true); } catch { }
        }
    }

    [Fact]
    public void TitleTextIgnoresOcrNoiseAndOnlyComicShapedPicturesCount()
    {
        Assert.False(CoverCheck.HasTitleText(new[] { "#3", "01", "oo", "øao" }));
        Assert.True(CoverCheck.HasTitleText(new[] { "#3", "KIRBY" }));
        Assert.True(CoverCheck.IsComicShaped(2063, 3131));  // Lunar hi-res comic
        Assert.True(CoverCheck.IsComicShaped(455, 700));    // PRH hi-res comic
        Assert.False(CoverCheck.IsComicShaped(1000, 1000)); // enamel pin / T-shirt
        Assert.False(CoverCheck.IsComicShaped(830, 669));   // tote bag
    }
}
