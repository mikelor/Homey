# Running Homey locally on your laptop (Aspire)

This is a supported, documented way to run the whole application on one PC with real data: your own search, no cloud, no Google or Azure account. It uses the .NET Aspire AppHost (`src/Homey.AppHost`), which starts PostgreSQL in a Docker container and the Api, Sync and Web projects as ordinary processes. The database **keeps its data between runs**.

Status: checked on the development laptop on 2026-12-08 (start, migrate, stop, start again with the data intact, a backup taken through Docker). The first real load of your tracker is the one step still to do by hand.

## What you need

- Windows with **Docker Desktop running** (the database is a container).
- The .NET 11 SDK and the Aspire CLI (already installed on this laptop).
- A `.env` file in the repository folder, copied from `.env.example`. For local use only the OneHome link matters; Google and Azure settings stay empty.

## First-time setup

1. **Start it.** In PowerShell, in the repository folder:

   ```powershell
   .\local-env.ps1
   ```

   This loads `.env`, creates the database password once (stored in the AppHost's user secrets, never in a file in the repository, never printed) and starts Aspire. Leave the window open. Stop everything with Ctrl+C in that window.

2. **Open the pages** at <http://localhost:5201>. The Aspire dashboard (logs, health, ports) opens at the address the window prints.

3. **Add yourself** (and anyone else who will sign in), in a second PowerShell window:

   ```powershell
   .\local-tool.ps1 admin members add "Mike" you@example.com
   .\local-tool.ps1 admin members list
   ```

   On the sign-in page, the "Local development" box lists the members; pick yourself. There is no password: this sign-in exists only when Homey runs in Development on this machine, and the pages are reachable only from this laptop (loopback).

4. **Load your tracker once** (read-only on the spreadsheet; safe to repeat, because homes already imported are left alone):

   ```powershell
   .\local-tool.ps1 import "C:\Users\mike\OneDrive\Documents\HomeSearch\favorites_tracker.xlsx" --dry-run
   .\local-tool.ps1 import "C:\Users\mike\OneDrive\Documents\HomeSearch\favorites_tracker.xlsx"
   ```

   The first command shows what would happen and saves nothing. Use the file you keep current (see the note in the project memory about which copy is the latest).

5. **Get today's listings** with the Refresh button in the web pages, or:

   ```powershell
   .\local-tool.ps1 sync --once
   ```

   This reads your OneHome favorites (read-only, throttled, honest user agent) using the link in `.env`.

6. **Turn on backups** before you rely on the data (next section).

## What you can do in the pages

- **Tour-day sheet:** on the Tours page, "Open the tour-day sheet" shows one day's stops (days with a dated tour appear as buttons; it opens on the next one). Each stop has its photo, address, price, your showing note and preferred times, map links, and a link to record how it went. A map shows the stops as numbered pins joined by a dashed straight line (not driving directions). Stops start in the order of the shortest drive (the northernmost stop first, then always the nearest next one); use the up and down arrows to change it, and the order is remembered for that day. **Print this page** (or the browser's print command) gives a clean one-page version with a line to write notes on.
- **Listing links:** a home's page has an **Open in OneHome** button (for homes OneHome knows) and, for homes you added by pasting a Zillow, Redfin or Realtor.com link, an **Open on Zillow** (or Redfin, Realtor.com) button. Homey keeps the pasted link tidied (https, no tracking query), shows it, and never opens it itself. The OneHome button points back at Homey (`/onehome/<id>`); Homey then adds your agent's key on its own side and sends you on to OneHome, so the key is never written into a page or the source. It does land in your browser's address bar and history once you are on OneHome, as it does when you click your agent's email. If no OneHome link is saved in `.env`, the button says so instead.
- **Cards:** each card now shows the subdivision under the address, the price per square foot beside the price ("$251/sq ft"), the HOA ("HOA $354/mo", always, then the all-in monthly cost after it when your mortgage numbers are set), and a purple **Relisted** chip (with the date) on any home that was relisted under a new MLS number; the chip stays.
- **Map pages use the whole window width** and a taller map, and show each home's photo: in the popup that opens when you tap a pin, and as a small picture at the start of each row under the map (homes without a saved photo just have no picture).
- **The table under the map** is a real table with the columns Nickname, MLS #, Address, Price, HOA, Square footage and Price per sq ft (a dash where something is not known). The coloured number in the first column is the pin's number, so a row and its pin are easy to match; photos are shown beside the nickname. On the map page, the nickname, the photo and the pin popup ("Open in OneHome") open the home **in OneHome in a new tab** (a home with no OneHome page opens its Homey page instead). **Printing the map page** gives one portrait page with the table on top and the map below it, the map fitted tightly to the homes in the table. Use **Print this page** above the table (it sets the map to its printed size and waits for the map pictures before printing; plain Ctrl+P also works, but the map pictures may not have time to load). The type shrinks as the number of lines grows (homes plus group headings: up to 24 at a comfortable size, up to 46 still legible, more than that very small) and the map gets a little shorter to make room; photos and zoom buttons are left out and the numbered colours are kept. **Export to CSV** above the table downloads the same homes, in the same order and with the same selection, as a spreadsheet (MLS #, Nickname, Address, Price, HOA per month, Square footage, Price per sq ft, then the map number, stage and group; plain numbers, no $ or commas). The MLS # is the first column.
- **Sort:** under the chips on the Homes page, the **Sort** menu orders the list: **Cluster** (north to south, south to north, west to east or east to west: homes close together are grouped, no group wider than the **Cluster size** you pick, Tight 1 mile, Neighborhood 1.5 miles by default, or Wide 2 miles, each under a heading like "Jade Ridge + 2 nearby" with the count and price range; homes with no position come last), **Subdivision** (the same directions, one group per subdivision, with "Amd" and "Phase 3" tails dropped), **Price**, **Price per sq ft**, **Square feet** and **Days on market** (each low to high or high to low; homes without the value go last). The choice carries over to the other chips and is remembered in this browser; **Cluster: north to south** (Neighborhood size) is the default; "Usual order" (ranked first, then score, then name) is one of the choices, and your choice is remembered. Days on market count from the day OneHome says the listing went on the market, and stop when the listing ends (withdrawn, sold). Areas come from OneHome's subdivision, with "Amd" and "Phase 3" tails dropped so one neighbourhood is one group. The sync fills in subdivision and list day on its next run.
- **Map follows the sort, and a picked group:** the map opens in the same order as the list you came from (pins and the numbered list under it match the cards; sorted by area, the list gets area headings). To see only some homes: tick them on the Homes page and press **Show selected on map** in the bar at the bottom; the map then says "Selected homes" and has a link back to all of the chip.
- **Relists nobody favorited:** each sync also looks, for homes you are still following (not Passed, Toured: discarded, Lost or Closed) whose OneHome listing has ended (withdrawn, expired, cancelled, sold), for the same address listed again under a new MLS number, even if you never favorited the new listing. It searches OneHome by address (read-only, the same search used to link a home), at most 10 homes a run and not the same home again for 3 days. When there is exactly one other listing at that exact address, it is live, and Homey does not already hold it, it becomes a listing of the same home: the home takes the new MLS number and gets the usual Relisted chip, history line and (if the price changed) price change, and your stage and notes stay. Homey never favorites it on OneHome for you. Homes with a unit number are skipped (the search results do not give the unit), and two possible matches are left alone.
- **A passed home that comes back:** a new favorite at the address of a home you already have (for example one you passed on, listed again under a new MLS number) is not taken for a brand new home. Homey cannot be sure the old listing ended, so it does not merge them on its own; instead the list says "[new home] may be the same home as [old home] (MLS ..., passed)" at the top of every chip, both cards carry a **Possible duplicate** chip, the Refresh message says "1 new favorite looks like a home you already have" with a link, and the new home's page asks "Is this the same home?" (Yes merges them, the passed home stays passed; No is remembered).
- **Relisted homes:** if a home is withdrawn and comes back under a new MLS number, the next sync folds the two into the one home you already have (same address, old listing ended): it keeps your stage, notes and ratings, takes the new MLS number, and keeps the old listing in its history. The Refresh message says so too ("1 home was relisted under a new MLS number and merged into the home you already had", with an Open link to that home), and the note at the top of the list (on every chip) and of the home page stays for one day (the purple **Relisted** chip on the card, and the line in the home's history, stay for good), and days on market add up (for example "100 days on market (99 + 1)"). If it came back at a different price, that is in the history too as a price change ("Price dropped from $544,900 to $520,000"), and the price chart on the home page includes the old listing's prices. If Homey is not sure the two are the same home, the home's page asks "Is this the same home?" and you answer Yes or No.
- **Save as HTML:** on a home's page, **Save as HTML** (under "Save this home") downloads one file with the home's details (price, beds, baths, square feet, price per square foot, year built, HOA, tax, status, MLS #), the agent's description and **every photo**, shown as small pictures. Click a picture to open it large, with previous/next arrows (also the left/right arrow keys and a swipe on a phone), a "12 / 56" counter and the photo's caption when OneHome gives one; Esc or the cross closes it. The photos are embedded at the size OneHome gives (medium, about 1000 pixels wide), so the file is a single page that works offline and after the listing is gone; it is big (about 14 MB for 56 photos) and has no size limit. Homey fetches the photos from OneHome when you press the button (read-only), so a big listing takes a minute or two: the button says "Preparing the page..." meanwhile. The button is greyed out, with the reason beside it, for a home that has no OneHome listing or whose listing has ended (OneHome no longer shows its photos). Tick **Pictures only** beside the button to get just the photos and the lightbox: no address, price, facts, description, MLS number or date, and the file is named `photos-<number>.html` instead of after the address, so it is safe to pass on. The file holds nothing private: no nickname, stage, notes or ratings, and never the agent's key. A photo that cannot be downloaded is left out and the page says how many.
- **Passing from the inbox:** a home in the inbox (New candidate) now has a **Pass** button like Review does (pick at least one reason; "no longer available" is one of them). A toured home that is still in the running has **Discard** on its card. Homey never changes OneHome: a Passed home that is still a favorite there is marked "Still a favorite on OneHome" so you can open it (tap its photo) and give it a thumbs-down yourself.
- **Homes list on a bigger screen:** a phone shows one column as before. A tablet gets a wider list with bigger pictures. A laptop shows a grid of tiles (two across, three on a very wide monitor): the photo and the map side by side across the top, then the name, address, "4 bd · 3 ba · 2,262 sq ft", price and chips, with the move buttons in a row along the bottom. The small map on a card shows about 2 miles across, so you see the neighbourhood around the home. The sync now also reads bedrooms, bathrooms and square footage from OneHome, so homes that were not in your spreadsheet show them too (a good OneHome value replaces an older one; a missing one never erases what you have).
- **Map:** press **Show these homes on a map** under the chips on the Homes page (it shows the homes of the chip you are on), or **See it on the map** on a home. A home's nickname leads its line in the list and its popup (a home without one shows just its address). Pins are numbered and coloured by stage (the legend shows the colours); tap one for the name, price and a link. The list under the map has the same numbers in the same order, so a pin and its row are easy to match. Every home page also has links to open the spot in Google Maps, Apple Maps or OpenStreetMap. Locations arrive with the daily sync (or Refresh from OneHome), so a home added a moment ago may not be on the map until the next refresh. The map pictures come from OpenStreetMap, fetched and cached by Homey (light personal use only, as its tile policy asks); to use another provider set `Web:Tiles:UrlTemplate`.
- **Cards:** each home on the list shows its **photo** and, under it, a small **map** with a pin on the home (one map tile, fetched through Homey like the map page). Click the photo to open the home in **OneHome** in a new tab (the button on the home page does the same; the key is added by Homey and never appears in a page; a home OneHome does not have opens its page here instead). Click the small map to open the spot in **Google Maps** in a new tab. A home with no location yet has no small map until a refresh from OneHome fills it in.
- **Homes:** the ranked list, with chips **Active, Review, Tour, Toured, Passed, All** (a home shows under one of Active, Review, Tour or Toured, never two) and an **Add a home** box. A new candidate is not toured or passed directly: press **Send to review** on its page first, then **Want to tour** or **Pass** from there (**Back to the inbox** undoes a send to review). You do not have to open a home to move it: each card on the list has one-press buttons (**Send to review**; **Back to inbox**, **Want to tour** and **Pass** on a Review card; **Back to review** and **Pass** on a Tour card; Pass opens a small reason picker under the row). The buttons are always in the same order, on a card, in the select-several bar and on the home page: by the state each one leads to, earliest first, with the ways out last (Pass, then Went pending or sold). They stay on one row, even on a small phone, as do the chips at the top. To move several at once, tick the boxes on the cards and use the bar at the bottom of the list; Pass there asks for one reason shared by all of them. Paste a Zillow, Redfin or Realtor.com link, a street address, or an MLS number. Homey looks the home up in OneHome (and only there; a pasted link is never opened) and adds it as a New candidate. It refuses a neighbour or a guess, asks for the MLS number when two homes match, and never resets a home you already track.
- **Ranking:** drag homes by the handle (phone or mouse), or use the arrows, to set your order. The top five are the ones the digest treats as urgent. It works without scripts too, because the arrows are plain buttons.
- **Tours:** marking a home Want to tour opens a tour request. Enter the date your agent gives you, then after the visit record how it went: ratings, notes, and still in the running or not for us. Times are shown and typed in `Web:TimeZone` (default America/Los_Angeles) and stored in UTC.
- **A home's page:** a step chart of its price history, with price drops and rises marked.

### Why a page might look out of date after an update

Homey's own stylesheet and scripts are linked with a version made from their contents (`/app.css?v=3fa9c1b2e0`), and files without a version are re-checked by the browser every time, so an update shows up on the next page load with no need to clear the cache. (Before this, a browser could keep an old stylesheet with new pages, and buttons that should sit on one row wrapped.)

## Updating to a newer version

Stop Homey (Ctrl+C), pull the new code, start it again with `.\local-env.ps1`. The Api applies any new database migration when it starts. The R2 work has added several (the tours table, the photo table, the Needs review stage, home locations), each applied automatically. Take a backup first (`.\local-tool.ps1 sync --backup-now`); a migration that only adds a table is low risk, but it is your only copy of the data.

## Day to day

```powershell
.\local-env.ps1                       # start (Ctrl+C to stop)
.\local-tool.ps1 sync --once          # a sync now
.\local-tool.ps1 sync --digest-preview
.\local-tool.ps1 sync --backup-now
```

The Sync service inside Aspire also runs its daily 07:00 (Los Angeles time) sync, backup and digest, **but only if the laptop is awake and Homey is running at that time**. Locally it does not catch up on a missed run when it starts (`Sync__RunMissedOnStartup=false`); press Refresh or run `sync --once` instead.

A Refresh takes a minute or more. It keeps going even if you reload or leave the page (it stops only if Homey itself stops), and when it finishes the home list shows the result next time you open it. A refresh that was cut off because Homey stopped is recorded as failed ("Interrupted" or "Stopped") and keeps none of its changes; the next sync cleans up its record. After a refresh, wait five minutes before pressing it again, or use `.\local-tool.ps1 sync --once`, which is not limited that way.

If `.env` turns the email digest on (`Digest__Channels__1=email`), the local Sync service will send the daily digest email too. Digest files are always written to `src/Homey.Sync/digests`.

## Showing Homey to your partner (dev tunnel)

To let your partner open Homey on her own laptop for a while, switch on a Microsoft dev tunnel. It gives a temporary `https` link to the web page only (not the database, not the Api). Homey must be running on your laptop.

One time: `winget install Microsoft.devtunnel`, then `devtunnel user login` (sign in with your Microsoft or GitHub account).

```powershell
.\local-env.ps1 -Tunnel                        # opens the link and prints it; it closes by itself after 4 hours
.\local-env.ps1 -Tunnel -TunnelHours 2         # ...after 2 hours instead (1 to 72)
.\local-env.ps1 -StopTunnel                    # close the link now
```

Send her the link it prints. She picks her name on the sign-in page. **Know what this means:** the link is open to anyone who has it (it is long and not guessable, and it stops when you close it or the time is up), and the local sign-in has no password, so anyone with the link could sign in as either of you and change things or press Refresh. That is acceptable for a short, deliberate share with nothing secret in the pages; close it as soon as she is done. For a stricter version add `-TunnelLoginRequired`: visitors must then sign in to Microsoft or GitHub and be allowed by you (`devtunnel access create`), which suits a work account in your organization but is awkward for a personal account. Closing the laptop lid or restarting stops the link. The script keeps its own notes in `.local-tools/devtunnel.json` (git-ignored); `-StopTunnel` closes only the tunnel (and its timer) recorded there, never another devtunnel, and asking for different access (for example adding `-TunnelLoginRequired` to a tunnel that is already open) closes the open one and opens a new one with the new setting.

## How the data is kept

| What | How |
|---|---|
| The database | PostgreSQL 18 in the container `homey-postgres`, data in the Docker volume **`homey-postgres-data`**. Stopping Homey stops the container and leaves the volume. |
| Why a fixed volume name | Aspire's default name depends on the folder the project lives in. Moving the repository would quietly start an empty database. |
| Why a fixed password | Aspire's default is a new random password each run, and an existing database keeps the old one, so nothing could connect. The password lives in user secrets (`Parameters:homey-db-password`) and `local-env.ps1` hands it to Aspire. |
| Why a pinned version | A data folder written by PostgreSQL 18 will not start under another major version. Upgrading means dump and restore. |
| Fixed address | The database listens on `localhost:54320` (loopback only), so `local-tool.ps1` and the backup job can find it. |
| One migrator | Only the Api applies database migrations when it starts, and Sync waits for it. Two at once race each other on a new database and one crashes. |

## Backups (turn these on)

The volume is the **only copy** of your data. Backups are encrypted (AES-256-GCM, key from your passphrase) so a synced folder never sees plain data. Add to `.env` (the two lines marked below are the ones you must choose):

```
Backup__Enabled=true
Backup__Store=folder
Backup__Folder=C:\Users\mike\OneDrive\HomeyBackups        # a folder your OneDrive app syncs
Backup__Passphrase=<a long passphrase>                    # also keep a copy OFFLINE; without it a backup cannot be opened
```

`Backup__Store=folder` is the default; `onedrive` (direct upload through an Azure app registration) is the other choice and is not needed on a laptop. The dump runs `pg_dump` **inside the database container** (`Backup__DockerContainer=homey-postgres`, set by the AppHost), so you do not need PostgreSQL tools on the laptop.

Take one now and confirm a `.hybk` file appears in the folder:

```powershell
.\local-tool.ps1 sync --backup-now
.\local-tool.ps1 sync --backup-list
```

The 07:00 job also backs up, keeping 14 days (never fewer than 3). If the laptop is off at 07:00, no backup is made that day, so run `--backup-now` after a long session of edits.

**Restore** to a scratch copy (never touches the live data): set `HOMEY_BACKUP_PASSPHRASE`, then `.\restore-prod-copy.ps1 -BackupFile <file> -Remove`. To rebuild the live database from a backup, stop Homey, remove the volume (below), start Homey so it creates an empty migrated database, then restore the plain dump into it with `pg_restore --clean --if-exists` (get the plain dump with `.\local-tool.ps1 admin backup decrypt <in.hybk> <out.dump>`).

## Things to know before you rely on it

1. **One copy, on one disk.** Docker Desktop reset, uninstalling Docker, `docker volume rm homey-postgres-data`, or `docker volume prune --all` / `docker system prune --volumes --all` delete the data. Do not run those. A plain `docker volume prune` leaves named volumes alone.
2. **Disk encryption.** The database and the backups hold personal and financial details about your search. Keep BitLocker (or equivalent) on, and keep the OneDrive folder private.
3. **The database password is in user secrets.** If you set up a new laptop, the password will not be there, and an old volume cannot be opened. Restore from a backup instead.
4. **The local sign-in has no password.** That is fine bound to loopback on a laptop you control. Do not expose the web port to a network, and never use this configuration to host the site for others (production uses Google sign-in). The one deliberate exception is the short-lived dev tunnel for your partner (see "Showing Homey to your partner"): switch it on only when she needs it and off afterwards.
5. **Two places must not both run the daily job.** When Homey later runs on Fly, stop or disable the local Sync service (for example `Sync__Enabled=false`), or both will read OneHome and send digests, from two different databases. Moving local data to Fly means restoring a backup there.
6. **The OneHome link is a credential** and expires; when a sync says it "needs a new link", ask the agent for a fresh one and update `.env`. How long a link lasts is still to be measured.
7. **Stop with Ctrl+C.** Killing the window can leave the database container running; remove it with `docker rm -f homey-postgres` (the volume is untouched).
8. **Old R0 volume.** `homey.apphost-fe4ea9c922-postgres-data` is left over from earlier experiments with a different password. Nothing uses it. Remove it with `docker volume rm homey.apphost-fe4ea9c922-postgres-data` once you are sure you want nothing from it.
9. **What is not covered locally:** Google sign-in, the Azure/OneDrive upload, and Fly. They are unchanged and documented in [deployment.md](deployment.md) and [google-sign-in.md](google-sign-in.md).

## Files

| File | Purpose |
|---|---|
| `local-env.ps1` | Loads `.env`, creates the database password once, starts the AppHost. `-NoRun` only loads the settings. |
| `local-env.ps1 -Tunnel` / `-StopTunnel` | Opens or closes the temporary dev tunnel link for your partner. |
| `local-tool.ps1` | Runs `admin`, `import` or `sync` against the local database. It builds into `.local-tools/` (git-ignored), so it works while Homey is running; `dotnet run` would fail because the running Sync service has its own files locked. |
| `src/Homey.AppHost/Program.cs` | The Aspire model: database, Api, Sync, Web, and the settings passed through to Sync (`Backup:*`, `Digest:*`, OneHome link). |
