## What's new
- **Cash, Card or Split at checkout:** pick how each sale is paid (typing
  cash still makes it a cash sale). The receipt says how it was paid.
- **End of Day:** count the drawer's bills at opening and closing, and the
  POS shows the day's sales, cash vs card, and whether the drawer is over or
  short. Printable.
- **Sales Reports:** any date range by day, week or month, with sales by
  publisher and top series. Printable.
- **Trades read cleanly:** "ABSOLUTE BATMAN TP VOL 01" shows as "ABSOLUTE
  BATMAN Vol. 1" with a TP badge, and Series Browse shows one slot per
  volume instead of a card for every printing.
- **Checkout shows how many bags & boards** the sale needs (single issues).
- **New Books search stays in the month you picked.**
- **Cover pictures are filed by publisher** (`Series\<Publisher>\<Series>`),
  moved by themselves on first start. Unused pictures go to a `Not used`
  folder; nothing is deleted.
- **A tidy download:** the zip now holds just `ComicPos.Web.exe`, the
  `wwwroot` folder and two settings files, not hundreds of loose files (.NET
  is packed inside the exe). Updating an older install moves its leftover
  files into the data folder's `Updates` folder by itself on first start.
- **Import pull lists from League of Comic Geeks:** Customers → Import from
  LOCG. Pick the Subscriptions file downloaded from your LOCG store page; it
  previews first, adds only what's new and never removes anything. Or save
  the download into the **LOCG Import** folder in the POS data folder
  (`%LOCALAPPDATA%\ComicPos\LOCG Import`, changeable in Settings) and the POS
  imports it by itself within a minute. Series announced but not solicited
  yet wait and are added once Lunar or PRH lists them, and LOCG's start years
  replace the POS's guesses. The Dashboard reminds you after a week without
  an import.
- **Back issues from the Grand Comics Database** (comics.org, CC BY-SA 4.0):
  the index (about 3 MB) downloads by itself the first time it's needed, and
  a new install's first catalog fill now includes back issues from 2020 on.
- **Check everything** on Repair Catalog runs every sync and repair pass in
  one go, and offers to resume if it was stopped.
- The browser tab shows your store logo (or a Comic POS icon if none is set).

## Install on the store's register (Windows 10 or 11, 64-bit)

1. Download **ComicPOS-…-win-x64.zip** below and unzip it somewhere permanent,
   e.g. `C:\ComicPOS` (not your Downloads folder).
2. Double-click **ComicPos.Web.exe**. The first time, Windows may say
   "Windows protected your PC" (the app isn't code-signed): click
   **More info → Run anyway**.
3. Your browser opens Comic POS at <http://localhost:5080>. A black window also
   opens: that is the POS itself running. **Minimize it, don't close it**;
   closing it stops the POS.
4. First start: the **Set up your store** screen asks for your store's name,
   sales tax, and your own name and PIN - that becomes your login. Add your
   staff afterwards in **Settings → Workers**. (Installs still on the old
   built-in Admin/9876 login get this screen once, from v1.0.4.)

The catalog fills itself: on the first start Comic POS downloads every
Lunar week and PRH catalog (with cover pictures) from the distributors in
the background - a few hours, nothing to click; the Dashboard shows progress
and the store can be used meanwhile. After that it syncs each week by itself.

Nothing else to install: the .NET runtime is inside the zip. Everything runs
on this PC and works without internet (internet is only needed to fetch new
releases and cover pictures from Lunar and PRH).

### Start it with Windows
Press **Win + R**, type `shell:startup`, Enter, and put a shortcut to
`ComicPos.Web.exe` in that folder. Double-clicking it while it's already
running just opens the browser again.

### Where your data lives
Database, cover pictures, backups and distributor files are in
`%LOCALAPPDATA%\ComicPos` (paste that into File Explorer's address bar).
Back that folder up. To move to a new PC, copy the whole folder to the same
place on the new PC before the first start; cover pictures are re-pointed
automatically.

### Updating
Automatic from v1.0.2 on: Comic POS checks for a new version when it starts
and every 6 hours, downloads it in the background, and shows
**"Comic POS vX is ready - Restart & update"** at the top of the screen.
Click it when you're not in the middle of a sale; it restarts in about
10 seconds and the page reloads by itself. Your data is never touched.

Coming from v1.0.0 or v1.0.1 (no updater yet): close the black window,
unzip the new version over the old folder, and start it again once.
