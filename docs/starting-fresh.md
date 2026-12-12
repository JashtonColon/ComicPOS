# Starting fresh

How to wipe Comic POS back to a brand-new install, and which files to keep so
you don't spend hours re-downloading catalogs and covers.

Everything lives in the data folder, `%LOCALAPPDATA%\ComicPos\` (paste that
into the File Explorer address bar). Nothing in this code repository needs
deleting.

## Before you start

1. **Close Comic POS** (the browser tab *and* the `ComicPos.Web` window).
   Windows won't let you delete the database while the app has it open.
2. **Make a backup** you can go back to: Settings → Backup, or just copy the
   whole `ComicPos` folder somewhere safe.

## Delete these (the store's own data)

### The database

| File | What it is |
|------|------------|
| `comic_pos.db` | Every sale, customer, pull list, hold, worker and inventory item |
| `comic_pos.db-wal`, `comic_pos.db-shm` | SQLite side files, if present. Delete them **with** the database, never leave them behind |

On next start the app makes a new empty database and shows the
**Set up your store** screen.

### Settings

| File | What it is |
|------|------------|
| `store-settings.json` | Store name, tax rate, publisher list, LOCG folder |
| `email-settings.json` | SMTP login for the FOC email. Delete it if the new store uses a different email account |
| `store-settings.json.before-*` | Old copies from past changes. Safe to delete |

### Work-in-progress and logs

| File / folder | What it is |
|---------------|------------|
| `locg-waiting.json` | LOCG pull-list rows waiting for a match |
| `full-check.json` | Where a stopped **Check everything** run left off |
| `catalog-drive.tmp.db` | Leftover temp file, if present |
| `comicpos-log.txt`, `Logs\` | Logs |
| `LOCG Import\` | Old LOCG Subscriptions downloads (and its `Imported` / `Not imported` folders) |
| `Updates\` | Downloaded app updates. The app re-downloads as needed |

## Keep these (they take hours to download again)

The new database re-matches against these on its own, so keeping them makes
the first imports fast.

| Folder / file | What it is |
|---------------|------------|
| `DistributorArchive\` | Every Lunar weekly file and PRH catalog already downloaded |
| `CoverImages\` | Cover art |
| `GCD\` | Grand Comics Database back-issue index |
| `Figures\` | Figure images |
| `SourceFiles\` | Copies of imported files |
| `placeholder-image-hashes.json`, `publisher-ids-cache.json` | Small lookup caches |

Want a *truly* empty install (for example, handing a copy to a new store)?
Delete these too. The app rebuilds them, it just takes a while.

## Keep or move: backups

`Backups\` holds your old database backups. They don't affect a fresh start,
so keep them (or move them off the computer) unless you're sure you never
want that data back.

## After deleting

1. Start Comic POS. The **Set up your store** screen appears.
2. Enter the store name, tax rate, and your name and PIN.
3. Re-enter email settings (Settings) if you deleted `email-settings.json`.
4. New Books → **Fetch Everything** brings the catalog back. With
   `DistributorArchive\` kept, it mostly re-reads files already on disk.
