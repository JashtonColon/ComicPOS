## What's new
- **Connection box matches your theme:** when the page loses Comic POS for a
  moment (a restart, an update), the "reconnecting" box is now dark on the
  dark theme instead of a bright white box, and light on the light theme.
  It still reloads the page by itself when Comic POS is back. If Comic POS
  stays stopped for about 4 minutes, it says so and offers a **Reload**
  button.

From v1.0.14, v1.0.13 and v1.0.11, in case you skipped them:
- **Rename workers:** **Settings → Workers** has a **Rename** button next to
  Change PIN. A name can't be blank or the same as another active worker's.
  Past End of Day counts keep the name they were done under.
- **Fixed: Comic POS wouldn't start on a brand-new PC.** v1.0.6 to v1.0.12
  closed straight away when its data folder didn't exist yet - on any PC
  that never had Comic POS. Use this version for new installs.
- **The catalog flash drive question now comes after setup:** set up your
  store and login first; then the Dashboard asks **Fill your catalog** -
  **Yes - load it from E:\\** (your drive's letter), or **No - download
  everything**. The store is usable meanwhile either way, and the download
  waits for your answer.
- **Safer loading:** the drive is only read, and only the catalog (series,
  issues, covers, figures, distributor files) is copied from it - never
  logins, customers or anything else hidden in it.
- **Catalog flash drive - set up a new register in minutes, not hours:**
  on a PC that already has the catalog, **Settings → Make a catalog flash
  drive** puts every series, issue, cover and figure, with their pictures and
  the Lunar/PRH files, on a flash drive (about 17 GB - use a 32 GB drive;
  later runs only add what changed). It carries **no** customers, pull lists,
  sales, workers or settings, and stock starts at 0.

## Install on the store's register (Windows 10 or 11, 64-bit)

1. Download **ComicPOS-…-win-x64.zip** below and unzip it somewhere permanent,
   e.g. `C:\ComicPOS` (not your Downloads folder).
2. Double-click **ComicPos.Web.exe**. The first time, Windows may say
   "Windows protected your PC" (the app isn't code-signed): click
   **More info → Run anyway**.
3. Comic POS opens in its own window (at <http://localhost:5080>). From then
   on, start it from the **Comic POS** shortcut on the desktop or in the
   Start menu. Closing the window keeps the POS running in the background;
   **Settings → Stop Comic POS** stops it.
4. First start: the **Set up your store** screen asks for your store's name,
   sales tax, and your own name and PIN - that becomes your login. Add your
   staff afterwards in **Settings → Workers**. (Installs still on the old
   built-in Admin/9876 login get this screen once, from v1.0.4.)

Right after setup, the Dashboard asks **Fill your catalog**. Have a catalog
flash drive from another Comic POS PC? Plug it in and click **Yes - load it
from ...** - that skips the download below.

Otherwise (**No - download everything**) Comic POS downloads every
Lunar week and PRH catalog (with cover pictures) from the distributors in
the background, then JBK International's figures - a few hours, nothing to
click; the Dashboard shows progress and the store can be used meanwhile.
After that it syncs each week by itself.

Nothing else to install: the .NET runtime is inside the zip. Everything runs
on this PC and works without internet (internet is only needed to fetch new
releases and cover pictures from Lunar and PRH, and figures from JBK).

### Start it with Windows
Press **Win + R**, type `shell:startup`, Enter, and copy the **Comic POS**
shortcut from the desktop into that folder. Opening it while it's already
running just opens the window again.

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
