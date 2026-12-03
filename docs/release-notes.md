## Install on the store's register (Windows 10 or 11, 64-bit)

1. Download **ComicPOS-…-win-x64.zip** below and unzip it somewhere permanent,
   e.g. `C:\ComicPOS` (not your Downloads folder).
2. Double-click **ComicPos.Web.exe**. The first time, Windows may say
   "Windows protected your PC" (the app isn't code-signed): click
   **More info → Run anyway**.
3. Your browser opens Comic POS at <http://localhost:5080>. A black window also
   opens: that is the POS itself running. **Minimize it, don't close it**;
   closing it stops the POS.
4. First login on a new install: worker **Admin**, PIN **9876**. Change that PIN
   right away in **Settings → Workers**, then add your staff.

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
Close the black window, unzip the new version over the old folder (or into
a new one), and start it again. Your data is not in the app folder, so it's
kept, and database updates are applied automatically on start.
