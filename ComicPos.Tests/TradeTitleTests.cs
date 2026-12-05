using ComicPos.Core;
using Xunit;

namespace ComicPos.Tests;

// Real Lunar/PRH series names from the catalog (2026-12-03).
public class TradeTitleTests
{
    [Theory]
    [InlineData("PHANTOM ROAD TP VOL 03 (MR)", "PHANTOM ROAD Vol. 3 (MR)", "Trade Paperback")]
    [InlineData("SAVAGE DRAGON ULTIMATE COLLECTION HC VOL 04 (MR)", "SAVAGE DRAGON ULTIMATE COLLECTION Vol. 4 (MR)", "Hardcover")]
    [InlineData("INVINCIBLE UNIVERSE CAPES TP VOL 02 DIRECT MARKET EXCLUSIVE MARK ENGLERT CVR", "INVINCIBLE UNIVERSE CAPES Vol. 2", "Trade Paperback")]
    [InlineData("SAVAGE DRAGON COMPENDIUM TP VOL 01 ERIK LARSEN CVR (MR)", "SAVAGE DRAGON COMPENDIUM Vol. 1 (MR)", "Trade Paperback")]
    [InlineData("INVINCIBLE UNIVERSE CAPES TP VOL 02 MARK ENGLERT CVR", "INVINCIBLE UNIVERSE CAPES Vol. 2", "Trade Paperback")]
    [InlineData("TIGRESS ISLAND TP EPHK CVR (MR)", "TIGRESS ISLAND (MR)", "Trade Paperback")]
    [InlineData("HACK SLASH DLX ED HC CROSSOVERS (MR)", "HACK SLASH DELUXE EDITION CROSSOVERS (MR)", "Hardcover")]
    [InlineData("DEICIDIUM RETURNED OGN TP VOL 01 (MR)", "DEICIDIUM RETURNED Vol. 1 (MR)", "Trade Paperback")]
    [InlineData("GOES LIKE THIS TP (MR) (Previously on FOC 2/17/2025)", "GOES LIKE THIS (MR)", "Trade Paperback")]
    [InlineData("DEVIANT DLX ED HC SIGNED BOOKPLATE (BUNDLE OF 20) (NET)", "DEVIANT DELUXE EDITION SIGNED BOOKPLATE (BUNDLE OF 20)", "Hardcover")]
    [InlineData("Batman/Superman World's Finest Volume 10 Warlords TP", "Batman/Superman World's Finest Volume 10 Warlords", "Trade Paperback")]
    // Already clean (PRH) and single-issue names stay as they are.
    [InlineData("Amazing Spider-Man Vol. 1: Get Back Up", "Amazing Spider-Man Vol. 1: Get Back Up", null)]
    [InlineData("She-Hulk By Rainbow Rowell Omnibus Jen Bartel Cover", "She-Hulk By Rainbow Rowell Omnibus Jen Bartel Cover", null)]
    [InlineData("NIGHTWING", "NIGHTWING", null)]
    [InlineData("Midnight, Mass.", "Midnight, Mass.", null)]
    public void SplitsFormatOutOfTheTitle(string name, string title, string? format)
    {
        Assert.Equal((title, format), TradeTitle.Split(name));
    }

    [Fact]
    public void GroupsOneVolumesFormatsButNotItsSpecialEditions()
    {
        var vol1 = TradeTitle.GroupKey("ABSOLUTE SUPERMAN TP VOL 01 LAST DUST OF KRYPTON");
        Assert.Equal(vol1, TradeTitle.GroupKey("Absolute Superman Vol. 1: Last Dust of Krypton"));
        Assert.NotEqual(vol1, TradeTitle.GroupKey("Absolute Superman Vol. 2: Son of the Demon"));
        Assert.NotEqual(vol1, TradeTitle.GroupKey("ABSOLUTE SUPERMAN OMNIBUS HC VOL 01"));
        Assert.Equal(TradeTitle.GroupKey("TIGRESS ISLAND TP EPHK CVR (MR)"), TradeTitle.GroupKey("TIGRESS ISLAND TP (MR)"));
    }
}
