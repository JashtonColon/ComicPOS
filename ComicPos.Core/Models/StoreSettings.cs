namespace ComicPos.Core.Models;

public class StoreSettings
{
    public string StoreName { get; set; } = "Comic POS";
    public string Address { get; set; } = string.Empty;
    public string Phone { get; set; } = string.Empty;
    public decimal TaxRatePercent { get; set; } = 0m;

    // Full path to a logo image file on this machine (PNG/JPG), shown on
    // printed/on-screen receipts. Null/empty means "no logo".
    public string? LogoPath { get; set; }

    // Free API key from comicvine.gamespot.com/api/, used to look up new
    // issues for series the store carries. Null/empty disables that feature.
    public string? ComicVineApiKey { get; set; }

    // When the weekly new-releases check last ran, so the app knows whether
    // one is due (on startup, and roughly every Sunday while it's open).
    public DateTime? LastAutoFetchRun { get; set; }

    // Publishers the Lunar/PRH/Previews imports keep, comma-separated. A row is
    // kept when its publisher name CONTAINS one of these, ignoring case - so use
    // the shortest unique form: Lunar writes both "DC Comics" and plain "DC",
    // and "DC Comics" is not inside "DC". Blank = keep every publisher (that
    // includes book-trade ones like HarperCollins and Scholastic).
    public string? TrackedPublishers { get; set; } = DefaultTrackedPublishers;

    // Folder the POS watches for LOCG's Subscriptions export (LocgFolderWatcher).
    // Blank = "LOCG Import" inside the data folder.
    public string? LocgImportFolder { get; set; }
    public DateTime? LastLocgImportAt { get; set; }      // last successful import, for the Dashboard reminder
    public string? LastLocgImportSummary { get; set; }   // what the last file did, or why it failed

    // A new install's list (2026-12-03): the comic-shop publishers Lunar and
    // PRH carry, minus book-trade houses. Dynamite is Lunar's biggest publisher.
    public const string DefaultTrackedPublishers =
        "Marvel, DC, Image, Dark Horse, IDW, BOOM, Oni Press, DSTLRY, Dynamite, Titan, Mad Cave, Archie, Ahoy, " +
        "Vault, Massive, Bad Idea, AWA, VIZ Media, UDON, Valiant, Ablaze, Scout Comics, Zenescope, Behemoth, " +
        "Source Point, Humanoids, Rebellion, Fantagraphics, Drawn & Quarterly, Kodansha, Yen Press, Seven Seas, " +
        "Antarctic Press, American Mythology, Abstract Studio, Whatnot, Heavy Metal, Clover Press";

    // Where the Lunar/PRH distributor archive lives (source XLSX files and
    // per-series cover folders). Blank = DistributorArchive next to the database.
    public string? ArchiveFolder { get; set; }

    // Free account at metron.cloud - a cover-art source (see
    // MetronService) tried during Re-scan Existing for every issue still
    // missing a cover, ahead of GCD (GCD runs as the fallback when Metron
    // misses or is rate-limited - see AutoFetchService.RescanExistingBooks
    // for why that order was flipped). Unlike Comic Vine and GCD, Metron
    // has no anonymous tier at all - without this, Metron is simply
    // skipped rather than attempted anonymously.
    //
    // Metron's API used to accept your plain account username/password
    // (HTTP Basic Auth), but that was removed - it now requires a
    // per-account API token (sent as a Bearer token) instead, generated
    // from your metron.cloud account.
    public string? MetronApiToken { get; set; }

    // Selling (2026-12-11). Square Terminal: an access token from the Square
    // Developer dashboard (sandbox tokens while testing) and the paired
    // Terminal's device id. Blank token = card sales are typed in as before.
    public string? SquareAccessToken { get; set; }
    public string? SquareDeviceId { get; set; }
    public bool SquareSandbox { get; set; } = true;
    // Windows name of the receipt printer the cash drawer is plugged into.
    public string? ReceiptPrinterName { get; set; }
    public bool OpenDrawerOnCash { get; set; }
    // When a sale or a return finishes (2027-01-01): show the receipt on screen,
    // and/or send it straight to the receipt printer. A reprint always shows it.
    public bool ShowReceiptAfterSale { get; set; } = true;
    public bool AutoPrintReceipt { get; set; }
    // Loyalty: every LoyaltyEveryDollars a customer spends earns
    // LoyaltyRewardDollars of store credit. 0 = off.
    public decimal LoyaltyEveryDollars { get; set; }
    public decimal LoyaltyRewardDollars { get; set; }
    // Set when loyalty is turned on: only spending from then counts.
    public DateTime? LoyaltyStartedAt { get; set; }

    // On by default, unlike the FOC auto-email opt-in - a background
    // database backup has no outside-facing side effect to ask permission
    // for first (nothing sent anywhere, no email, no cost), so the safer
    // default is backups existing without anyone having to think to turn
    // it on. See MainForm's hourly tick / BackupService.
    public bool AutoBackupEnabled { get; set; } = true;

    // When the app last backed up the database on its own - separate from
    // a person clicking "Backup Database Now" in Settings, which always
    // runs regardless of this timestamp.
    public DateTime? LastAutoBackupAt { get; set; }
    // A second place every backup is also copied to (2026-12-06): a flash
    // drive or a OneDrive/Dropbox folder, so a dead disk doesn't take the
    // backups with it. Null = only the Backups folder.
    public string? BackupCopyFolder { get; set; }
    // Checkout's quick buttons for items with no barcode, "Name | price" per
    // line (see MiscItemPresets). Null = the built-in list.
    public string? MiscItems { get; set; }
    // Shows the fix-it fields staff don't need every day (2026-12-08): Inventory's
    // per-cover file upload, artist and description boxes.
    public bool DebugMode { get; set; }

    // Off cover price, what each distributor charges the store (2026-12-12).
    // Used for an item's cost when none was typed in (CostMath), so profit and
    // inventory value work from day one. 50% is a common comic-shop rate:
    // the store should check its own invoices. "Other" = figures, misc items,
    // anything not from Lunar or PRH.
    public decimal LunarDiscountPercent { get; set; } = 50m;
    public decimal PrhDiscountPercent { get; set; } = 50m;
    public decimal OtherDiscountPercent { get; set; } = 40m;

    // Selling discounts (2026-12-12), off cover price, comics and trades only.
    // Bin: books moved to the discount bin (Cover.InBin). Sale day: on from
    // SaleFrom to SaleTo (dates, both included) by itself; 0% or no dates = off.
    public decimal BinDiscountPercent { get; set; } = 40m;
    public decimal SalePercent { get; set; }
    // Sale day by kind (2026-12-20). SalePercent is front-bin books: single
    // issues not moved to the bin (they stay "front" until staff bin them).
    // Null = same as SalePercent, how a sale worked before this split.
    public decimal? SaleTradePercent { get; set; }
    public decimal? SaleBinPercent { get; set; }
    // Quick-button items with no barcode ("Back issue", "Dollar bin comic").
    public decimal SaleLoosePercent { get; set; }
    // Which quick items that % is for, by name (ticked in Settings). Null = the
    // ones whose name says "back issue" or "comic", as before the list existed.
    public List<string>? SaleQuickItems { get; set; }
    public DateTime? SaleFrom { get; set; }
    public DateTime? SaleTo { get; set; }

    // One-time data repair, applied automatically on the first startup
    // after this fix shipped (see Program.cs) - never surfaced in
    // Settings, never meant to be toggled by hand. Before this fix,
    // GCD/Metron cover lookups used a series-wide StartYear (often wrong
    // for a character relaunched many times, e.g. Wonder Woman's series
    // record was linked to the original 1942 Comic Vine volume) instead
    // of each issue's own release date, so a store could end up with the
    // wrong era's cover saved for issues that already looked "filled in"
    // (CoverImagePath was set, just to the wrong image) - something a
    // normal Re-scan never revisits, since it only fills in blanks. This
    // flag makes sure that one-time cleanup (clearing those wrong covers
    // so Re-scan can correctly refill them) runs exactly once, not on
    // every startup.
    public bool WrongEraCoverCleanupApplied { get; set; }

    // Set once BackgroundJobsService filled Issue.Format for books imported before it existed.
    public bool PrhFormatsBackfilled { get; set; }

    // Set once BackgroundJobsService moved the cover folders into publisher folders.
    public bool CoverFoldersByPublisher { get; set; }
    // Set once the move ran again to fix a publisher folder named like a series (2026-12-05).
    public bool CoverFolderNamesFixed { get; set; }

    // Set once a sync compared every book's picture with the distributor's (RefreshCoverPictures, 2027-01-01).
    public bool AllCoverPicturesChecked { get; set; }

    // Set once the first-start catalog fill (BackgroundJobsService) finished,
    // or was skipped because the store already had its catalog.
    public bool FirstCatalogFillDone { get; set; }

    // Set once a new store answered the Dashboard's "catalog flash drive?" question
    // (2026-12-06). Until then the first-start download waits - see CatalogDriveService.ChoicePending.
    public bool CatalogSourceChosen { get; set; }
}
