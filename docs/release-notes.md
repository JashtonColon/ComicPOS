## What's new
- **No more black window:** Comic POS starts quietly and opens in its own
  app window (no address bar or tabs). Closing that window leaves the POS
  running in the background so weekly syncs and backups keep going; to stop
  it, use **Settings → Stop Comic POS**.
- **A "Comic POS" shortcut** with its own icon appears in the Start menu
  (type "Comic POS" in Windows search), on the desktop, and in the app's
  folder on the first start.
- **Customer discounts:** give a customer a standing discount (e.g. 10%) in
  **Customers → Edit**. Every checkout for that customer gets it on each
  line; a clerk can still change a line by hand.
- **Zooming a cover works every time:** the picture shows at once and turns
  sharp as soon as the full-size image arrives, instead of often staying
  small and blurry.
- Fixed: 21 covers from AMP Comics that didn't show (moved into the right
  folder by themselves on first start).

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

The catalog fills itself: on the first start Comic POS downloads every
Lunar week and PRH catalog (with cover pictures) from the distributors in
the background - a few hours, nothing to click; the Dashboard shows progress
and the store can be used meanwhile. After that it syncs each week by itself.

Nothing else to install: the .NET runtime is inside the zip. Everything runs
on this PC and works without internet (internet is only needed to fetch new
releases and cover pictures from Lunar and PRH).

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
