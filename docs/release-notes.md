## What's new
- **No more logo in the corner.** The bar at the top of the window is now
  completely plain. The store's logo still shows on the taskbar.
- **Printed receipts:** more space between a book's name and its prices.

From v1.0.28:
- **The title bar blends in, for real this time.** Comic POS now opens in its
  own window instead of an Edge one, so the bar on top matches the page, light
  or dark. On Windows 10 it is plain black or white, the closest Windows allows.
- **After this update, close the old Comic POS window once** and open it again
  from the shortcut; the one that was open is still the Edge window. Your
  Dark/Light choice and the printer picked in the print window start fresh.
  Receipts set to print straight to a printer are not affected.

From v1.0.27:
- **Upcoming covers update first.** The scan now checks the pictures of books
  not out yet (and the last two weeks' releases) as its very first step, Lunar
  before PRH. In v1.0.25 that came last, after every older PRH book, so the
  new covers took until the end of a long scan to show. Older books are still
  checked once, at the end. Press **Sync Lunar & PRH** on the Repair Catalog
  page to get them now.
- If one distributor's pictures can't be checked, the other's still are.
- **You can see when a scan is done.** A banner on every screen - the lock
  screen too - shows what the scan is doing now, and when it's done says so
  with what it changed, until you press **OK**.
- **Fixed: a locked register no longer breaks a scan or repair.** Locking
  used to throw the page away: a Repair was cancelled, and a scan's result
  was lost. They now keep going, and the register still locks as before.
- The title bar no longer shows any text. (It was meant to match the page's
  color too, but stayed white; the next version fixes that.)

From v1.0.26:
- **New: "Check for updates" button** in Settings → Updates, next to the
  version you're on. Comic POS still checks by itself every 6 hours; this
  looks right away and downloads a new version if there is one. It says so if
  it couldn't check (no internet), and checking never restarts the app.
- **Fixed: automatic update checks could stop.** If GitHub took too long to
  answer, Comic POS didn't check again until it was restarted. Now it just
  tries again at the next check.
- **Printed receipts are easier to read:** there's now a clear gap between
  one book and the next, and a little space between a book's name and its
  prices. Receipts come out slightly longer.

From v1.0.25:
- **Fixed: covers that never got updated.** Distributors often list a book
  with early art (no title on it yet) and swap in the finished cover later.
  Comic POS only looked for the newer picture at PRH; now it asks Lunar too
  (Justice League Arctic Attack Special #1 showed the old art in the grid
  and the finished cover in the zoom). Books not out yet are checked on
  every scan. Older books are all checked once, so **the first scan after
  this update takes longer than usual**.
- **Fixed: "No cover" when the picture was there.** One failed load used to
  leave the placeholder up until you reloaded the page. Every page now tries
  again by itself, and the Dashboard refreshes when the weekly scan finishes.
- **A roomier printed receipt:** your store logo prints on top, each item's
  name gets its own line with Price, Dis(%) and Final in columns below, and
  the address no longer breaks in the middle of the zip code. The date and
  receipt number swapped places, on screen too. The logo is the one in
  Settings; with none set, the receipt just starts with the store name.
- The cover fixes apply at the next Sunday scan, or right away with
  **Sync Lunar & PRH** on the Repair Catalog page.

From v1.0.24:
- **Fixed: cover letters, properly this time.** v1.0.23 guessed that a
  Marvel book's incentives come after its regular covers - that was wrong
  (X-Orcists #1's Cover B went from "E" to "C"). Now a cover whose own label
  says its letter ("COVER B DIKE RUAN") gets that letter, and nothing is
  guessed. Store-exclusive covers keep their own letters, and Cover A stays
  the main first printing. Marvel books with no letter written anywhere go
  back to the order they had before v1.0.23. Holds move with their cover.
- **Fixed: upcoming books with the wrong month.** A book added from an early
  estimate kept that date (Absolute Green Lantern #23 showed in February; it
  streets March 3). Books not out yet now take the street date and FOC from
  Lunar's newest weekly file, so a book that slips moves with it. Books
  already out are not changed.
- Both fixes apply by themselves at the next Sunday scan, or right away with
  **Settings → Repair Catalog**.

From v1.0.23:
- **See the Sunday scan working:** while the weekly new-books scan runs, a
  banner across the top of every page says so. The **Audit Log** (Settings →
  Audit Log) gets a line when it starts and when it finishes, with how many
  new issues and covers it added - or why it failed - and a line when an
  update was installed before it.
- **Pick the quick items in a sale:** **Settings → Selling** lists your
  Checkout quick buttons with tick boxes; the ticked ones get the quick-items
  % on a sale day. Back issue and Dollar bin comic start ticked. Rename a
  button and tick it again.
- ~~Marvel incentives lettered after the regular covers~~ - this was wrong;
  see the cover-letters fix above.

From v1.0.22:
- **Print in one press:** with your receipt printer named in **Settings →
  Selling** (the same box the cash drawer uses), **Print Receipt** prints
  straight away - no browser print window - and the receipt screen closes.
  Receipts now print as clean text sized for the receipt paper. Without a
  printer set, Print still uses the browser's print.
- **A customer's receipts:** on a customer's page, **Receipts** lists every
  sale they made, newest first - reprint, return or void from there.
- **See everything on a sale:** every receipt row (a customer's, or Sales
  History → Receipts) has **Details**, which lists each item with its
  quantity, price, discount and total. **Hide** folds it back up.
- **Sale day by kind of book:** **Settings → Selling** has its own % off for
  front-bin books (single issues not moved to the bin), trades & collected
  editions, discount-bin books and loose back issues (the quick buttons
  named "back issue" or "comic"). Figures and other items are never on sale,
  and discounts still don't add up. Your old sale % carries over.
- **New books scan on Sundays:** the weekly Lunar & PRH check now runs when
  the store opens on Sunday (or the next opening, if you were shut). If a new
  Comic POS version is out, it installs that first, restarts, then scans -
  but never while a sale or a parked sale is open.
- **Parked sales are tucked away:** Checkout shows just **Parked sales (2)**;
  click it to see whose they are and resume one.
- **No more merch on the Dashboard:** pins, shirts and other product photos
  on plain backgrounds stay off the "Out this week" and "Coming up" rows.
- **Tidier pages:** the Settings tabs stay in the same place on every tab,
  and the Inventory and Customers buttons sit together on the right.

From v1.0.21:
- **Park a sale:** on **Checkout**, **Park sale** sets a cart aside ("my
  wallet's in the car") so you can ring up the next person, then **Resume**
  it. With a cart on screen the button says **Swap in** and trades the two.
  Parked carts stay while you move between pages, but not if the window is
  reloaded or closed.
- **Comic POS in the taskbar corner:** an icon behind the **^** (show hidden
  icons) arrow next to the clock. Right-click it for **Open Comic POS** or
  **Close Comic POS** (stops the server); double-click opens it.
- **Hold a book, faster:** on **Holds → + Hold a book**, type `batman 12`
  and press **Enter** - it goes straight to the hold form with the top
  match (the year shows which Batman). Enter works on a customer's page too.
- **Edit quick items:** **Quick items → Edit options** - change a name or a
  price right in the list.
- **Open drawer (no sale)** on Checkout for making change, when a receipt
  printer is set up. Every use goes in the **Audit Log**.
- **Price changes are logged:** a price lowered or discount added by hand at
  the register goes in the **Audit Log** with who, the receipt and the old
  and new price.
- **Books & Taxes moved** to a tab in **Settings** (managers only).
- **Fixed: wrong day on sales.** With the register left open overnight, the
  first sale of the morning was dated the night before - wrong in End of Day
  and reports. Sales are now dated when they're paid.
- **Fixed: store credit spent twice.** Two registers (or Checkout and the
  Customers page) could spend the same credit. The sale now checks the
  balance again when it's completed, before any card is charged.
- **Fixed: voided deposits still showed as paid** on the hold. Voiding one
  now takes it off the hold.
- **Fixed: void said "$0.00"** for a deposit or gift card. It now shows the
  money actually taken, there and in the Audit Log.
- **Cart prices** accept `$12` and round to the cent; discounts accept `10%`.

From v1.0.20:
- **Discount bin:** books that sat on the wall too long and got bagged ring
  up at a discount by themselves - 40% off unless you change it in
  **Settings → Selling**. On **Inventory**, press **Move to bin** and scan
  each book as you bag it (**Back to the shelf** and **Undo** fix mistakes).
  Each cover in Inventory shows **In bin** and has its own To bin / Back to
  shelf button.
- **Sale day:** in **Settings → Selling**, set a % off with from and to
  dates (the same date twice for one day) - Black Friday, Christmas, the
  store's anniversary. It turns itself on and off, and Checkout shows a
  banner while it's on. Comics and trades only.
- **Discounts don't add up:** a book gets the biggest of the bin, the sale
  and the customer's own discount. A line changed by hand stays as it is.

From v1.0.19:
- **Books & Taxes** (a **Settings** tab since v1.0.21, managers only) -
  for year-end and your accountant:
  - **What your stock is worth**, at cost and at cover price, by publisher.
    Export it after closing on Dec 31.
  - **Store credit owed:** what customers can still spend, as of any date.
  - **Write-offs:** every copy written off as damaged, stolen or lost.
  - **Accountant's export:** one journal entry per day for QuickBooks or
    Wave (sales, tax, cost of goods, store credit, write-offs).
- **What things cost:** a **Cost** box on **Inventory** and **Figures**. Left
  blank, cost is cover price minus your distributor discount - set your real
  Lunar / PRH / other discounts in **Settings**. Each sale keeps the cost it
  had that day.
- **Profit on Sales Reports:** gross profit and margin, for managers only.
- **Tax-exempt customers:** tick **Tax exempt** on a customer (certificate #
  required). Their sales are charged no tax, the receipt says so, and
  reports show exempt sales on their own line. (The old WinForms app still
  charges them tax.)
- **Write off** a damaged, stolen or lost copy from **Inventory** or
  **Figures**: it comes out of stock with a reason.
- **Side menu groups no longer fold:** everything fits, so it all shows.

From v1.0.18:
- **Holds page** (side menu): every open hold, grouped by customer, with
  where each one stands - in the store, spoken for, on order, or the date it
  comes out. **Mark ordered**, take a **deposit** (kept as their store
  credit), and click a note to read and edit it in a big box.
- **Easier "Hold a book":** typing `batman` shows the current Batman first.
  Something not in the catalog (a statue, a trade)? Hold it as typed.
- **Holds speak up:** Checkout lists the customer's holds and their notes,
  and adding stock in **Inventory** to a held cover says whose it is.
- **Pull boxes:** **Customers → Pull boxes** shows who hasn't picked up their
  books, how many, what they're worth and how long they've waited.
- **Pulls turn themselves off** when a series has gone quiet (nothing coming
  and no issue for 6 months, longer for series known for long breaks), and
  back on when it returns. They're listed on the customer's page with
  **Turn back on**, which keeps that pull on through breaks.
- **FOC Report says what to order:** per cover, pulls and holds plus shelf
  copies based on how the series sells, and what's left on the shelf.
- **Selling:** sell gift cards / store credit, a loyalty reward (store credit
  for every $X spent), card payments on a Square Terminal, and opening the
  cash drawer through the receipt printer. Set them up in **Settings →
  Selling**.
- **Managers:** Settings, Void and changing store credit by hand now need a
  manager. Everyone who already had a login is a manager; click **Manager ✓**
  next to a worker in **Settings → Workers** to make them staff. The **Audit Log** shows who voided, returned or
  changed what.
- **Accounting CSV:** **Sales Reports → Export CSV**, one row per day.
- **Shorter side menu:** two groups, Store and Catalog. FOC Report, Distributors, Import and the Audit Log are tabs at the
  top of **Settings**, and Dark/Light is in **Settings → Look**.
- **Removed:** email (the FOC email and the email settings) and the "With
  pictures only" filter.
- **Faster popups**, themed tick boxes, and Dynamite's "DF" cover listings no
  longer show up as their own series (**Repair Catalog Data** removes ones
  already imported).

From v1.0.17:
- **Dashboard arrows only when they do something:** on the "Out this week"
  and "Coming up" rows, the back arrow is hidden at the start of the row and
  the more arrow at the end.
- **Settings says it saved, where you clicked:** the "saved" (or error)
  message now also shows next to the **Save Settings** button at the bottom
  of the page, not only at the top.

From v1.0.16, in case you skipped it:
- **Receipts** (a tab in **Sales History**): every receipt of a day, walk-ins
  included. Pick the day,
  then **reprint**, **return** some items, start an **exchange**, or **void**
  it. Receipts now say which worker rang the sale up.
- **Returns and exchanges:** a return puts the items back in stock and gives
  the money back the way it was paid, or as cash, card, or store credit (store
  credit only if the sale had a customer). An item can't be returned
  twice. An exchange puts the returned items in the cart, so you ring up the
  new ones and only the difference is paid.
- **Items with no barcode:** Checkout has quick buttons for back issues, the
  dollar bin, bags & boards, snacks and the like. You can change the price
  each time. Edit the list in **Settings** (one `Name | price` per line).
- **Backups:** **Settings** can also copy every backup to a second folder (a
  flash drive, OneDrive or Dropbox). **Restore a backup** puts an older one
  back; what was there before is saved first.
- **Hold a book from anywhere:** open any book in **New Books**, **Series
  Browse** or **Collected Editions** and press **Hold a copy**. Or open a
  customer and press **Hold a book...**, type the series and number (e.g.
  `Batman 12`) and pick it. Their holds are listed on their page, with
  **Picked up** and **Cancel hold**.
- **Popups close smoothly:** book details, the big cover view and every other
  popup now fade out when closed instead of vanishing.
- **Tidier Inventory:** no FOC date column, and a cover's list shows just the
  cover, barcode, price and stock. The picture upload, artist and description
  boxes are still there when **Settings > Debug mode** is on.
- **Shorter customer list:** the list of all customers shows just names. Email
  and phone are on each customer's own page.
- **Dashboard on one screen:** "Out this week" and "Coming up" are one row of
  covers each, sized to fit the screen. Swipe, or use the arrows, to see more.
- **Sharper taskbar icon:** the yellow POS bubble was redrawn with bolder
  letters so it reads clearly on the taskbar instead of a blur.
- **Count the drawer only at closing:** End of Day no longer asks for an
  opening count. The cash stays in the drawer overnight, so last night's
  closing count is today's opening.
- **No more address box in the corner:** pointing at the side menu, or at
  any link on a page, no longer pops up a little `localhost:5080/...` box in
  the bottom-left corner.
- **PIN safety:** after 5 wrong PINs a worker has to wait a bit before trying
  again, and the wait grows with each further wrong PIN (5 minutes at most).
- **New books day:** tick **New books day** on **Inventory** when checking
  in a shipment. After each **Save Item** you see who pulls that book and who
  has it on hold, then **Next book** opens the next scan.
- **Exact cash is accepted:** prices, discounts and tax are rounded to the
  cent, so the total on screen is exactly what's charged (the register used
  to refuse exactly $4.26 for a $4.26 sale).
- **New solicitations sooner:** the weekly Lunar & PRH sync now also adds
  upcoming books from PRH's publisher PDFs, and it no longer re-runs every
  hour when a book needs a manual look.

From v1.0.15:
- **Connection box matches your theme:** when the page loses Comic POS for a
  moment (a restart, an update), the "reconnecting" box is now dark on the
  dark theme instead of a bright white box, and light on the light theme.
  It still reloads the page by itself when Comic POS is back. If Comic POS
  stays stopped for about a minute (since v1.0.16), it says so and offers a
  **Reload** button.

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
   **Settings → Stop Comic POS**, or right-clicking the Comic POS icon by
   the clock (behind the **^** arrow) and choosing **Close Comic POS**, stops it.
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
After that it checks for new books every Sunday by itself.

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
From v1.0.22, Sunday's new-books check installs a waiting update by itself
first, as long as no sale or parked sale is open.

Coming from v1.0.0 or v1.0.1 (no updater yet): close the black window,
unzip the new version over the old folder, and start it again once.
