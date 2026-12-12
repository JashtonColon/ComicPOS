# Backups: what the store has now, and better options

## What it does now (set 2026-12-11)

- Every day the app writes a full copy of the database (`VACUUM INTO`, a
  consistent snapshot even while the app runs) to `Backups\` next to the
  database, keeping the last 30.
- Each of those is also copied to the **second folder** in Settings
  ("Backup copy folder"). On this PC that is now `F:\ComicPos-Backups\Daily`,
  which also keeps the last 30.
- If F: is unplugged, the backup still happens. Settings shows why the copy
  failed, and the next day's backup tries the copy again.

Why a second place: a backup on the same disk dies with that disk. F: is a
separate USB drive, which covers a dead D: drive. It does **not** cover theft,
fire or a power surge, because F: sits next to the PC.

Note: F: is a WD easystore **USB hard drive**, not an SSD. That is fine for
backups (they're written once a day), just slower for pictures.

## Options for real (offsite) backups

All of these work by pointing "Backup copy folder" at a folder, or by copying
`F:\ComicPos-Backups\Daily` somewhere else. No code changes are needed.

| Option | Cost | Effort | Protects against | Catch |
|---|---|---|---|---|
| **A synced cloud folder** (OneDrive, Google Drive, Dropbox): set the backup copy folder to e.g. `C:\Users\<you>\OneDrive\ComicPos Backups` | Free up to 5-15 GB; each backup is a few MB to ~100 MB | 5 minutes | Dead disk, theft, fire | Point it at the **backups** folder only, never at the live `comic_pos.db`. A sync client copying a database while it's in use can corrupt the synced copy. |
| **Backblaze B2 or similar + rclone**, run by a Windows scheduled task each night | About $6 per TB per month, so cents for this store | An hour to set up | Everything above, plus ransomware if the bucket keeps old versions | Needs an account and an access key, which you set up yourself. |
| **Two external drives, swapped weekly** (one at home) | ~$60 a drive | A habit | Theft, fire (one week behind) | Only as good as remembering to swap. |
| **Windows File History** on the backups folder | Free | 10 minutes | Dead disk, accidental deletes | Still local unless its target is a network or cloud drive. |

**Recommendation:** keep F: as it is, and add a synced cloud folder as a third
copy. The app copies to one folder, so either set that folder to the
OneDrive/Google Drive one and let F: be the manual copy, or keep F: in the app
and have the sync client watch `F:\ComicPos-Backups\Daily`. That gives you
on-site and off-site copies with no new software.

## Restoring

Settings > Backups lists the backups and restores one; the app keeps a copy of
the current database first. A backup file from F: or the cloud can be copied
into the `Backups\` folder to show up in that list.
