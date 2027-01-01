using ComicPos.Data;
using Xunit;

namespace ComicPos.Tests;

// 2027-01-01: Lunar swaps in the finished cover under the same product code.
public class NewerPictureTests
{
    // The start of a PNG is enough: signature, IHDR, width, height.
    private static byte[] Png(int width, byte art, int height = 276) =>
        [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 0, 0, 0, 13, 0x49, 0x48, 0x44, 0x52,
         0, 0, (byte)(width >> 8), (byte)width, 0, 0, (byte)(height >> 8), (byte)height, 8, 2, 0, 0, 0, art, 0, 0, 0];

    [Fact]
    public void TakesAChangedPictureButNeverASmallerOne()
    {
        Assert.False(AutoFetchService.IsNewerPicture(Png(180, 1), Png(180, 1))); // same picture
        Assert.True(AutoFetchService.IsNewerPicture(Png(180, 1), Png(180, 2)));  // final art, same size
        Assert.False(AutoFetchService.IsNewerPicture(Png(900, 1, 1380), Png(180, 2))); // the store's own big upload stays
        Assert.True(AutoFetchService.IsNewerPicture(Png(338, 1, 450), Png(295, 2, 450))); // final art, narrower shape
        Assert.False(AutoFetchService.IsNewerPicture(Png(180, 1), [1, 2, 3]));   // not a picture
    }
}
