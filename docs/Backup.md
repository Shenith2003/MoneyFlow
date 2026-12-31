# Protecting and recovering MoneyFlow records

## Before entering financial data

Use a private Windows account. Keep the system drive and any removable drive containing receipts or exported reports encrypted. MoneyFlow stores its SQLite database under `%LOCALAPPDATA%\MoneyFlow\moneyflow.db`. It works offline. Database files, SQLite recovery files, exports, and receipt images are readable by processes with file access. The program does not encrypt the live database.

Open **Backup & restore → Set password or PIN** to require a credential at startup and after inactivity. A password needs 12 characters or more. A numeric PIN needs at least six digits. Choose a longer password for better protection. Use **Ctrl+L** to lock immediately. Enter the current credential under **Manage lock** to change it, change the timeout, or remove the lock.

The lock protects the MoneyFlow interface. An administrator or a program acting as your Windows user could still read or modify the files. Keep your Windows account secure and lock Windows when leaving the computer. Idle checks run every five seconds while the UI is available and pause during modal background work. Windows Hello is not integrated.

## Create and verify an archive

1. Open **Backup & restore → Choose folder**. Choose a private destination with free space, ideally a different physical drive. The default folder sits beside the live database and will be lost with that drive.
2. Select **Back up now**. Enter and repeat a separate passphrase of at least 12 characters. Save it in a password manager separately from the archive. MoneyFlow provides no recovery key.
3. Wait for the verified archive location. Each backup gets a new `.mfb` filename. The list shows the latest 30 versions in the selected folder. MoneyFlow does not prune older archives.
4. Select **Verify** next to an archive, or **Verify file** for another location. Enter the passphrase used for that version. A successful check shows the number of posted transactions.
5. Keep copies of linked receipt images and other file attachments. The archive contains the database including journal lines, settings, schedules, and attachment paths. Referenced files must be backed up separately.

For automatic backups, choose **Set schedule**, enter a passphrase and interval, then select **Enable and back up**. The first archive is created immediately. Future checks run only while MoneyFlow is open and unlocked. After downtime, the next check saves one snapshot if the interval has elapsed. The app retries a failed automatic backup after 15 minutes. Turning off the schedule removes its stored passphrase and leaves existing archives untouched. Maintain free space for a full database snapshot and archive verification.

## Restore

1. Make sure this is the regular MoneyFlow window. A sample workspace is temporary. Close any external programs using the database.
2. Place the archive on an accessible drive. Choose **Backup & restore → Restore file**, or **Restore** beside a known archive. Only restore files you trust.
3. Enter the archive passphrase. Check the reported transaction count and safety-copy destination before confirming replacement. A restore replaces all profiles, accounts, journals, and database settings together. It cannot merge two histories.
4. MoneyFlow verifies the incoming archive and creates a verified backup of the existing database with the **incoming archive passphrase**. If either step fails, replacement does not start. After restoration, record the safety archive path and reopen MoneyFlow. Restore the safety archive to undo a mistaken replacement.
5. Check the newest transactions and physical counts. Restore linked files separately to their recorded paths. Confirm the backup destination, automatic schedule and lock settings on the new machine.

If the program cannot open the existing database, preserve the entire data directory, including any SQLite sidecars, before attempting recovery. Use a fresh Windows account or a different PC with the same MoneyFlow version to restore a verified archive. Keep the original files intact until the recovered data has been checked. Do not copy an active SQLite database as a substitute for an archive.

## Credentials and failure modes

- The local settings file `security.dat` is protected using [Windows DPAPI for the current user](https://learn.microsoft.com/en-us/dotnet/standard/security/how-to-use-data-protection). It stores the lock verifier, backup preferences and, when enabled, the scheduled backup passphrase. It stays on the current Windows profile during a restore. The manual backup passphrase is not saved by that operation.
- If you lose your app password or local Windows profile, restore a known archive into a fresh profile. If you lose an archive passphrase, the app cannot reset it. If the live records are still available, make a new backup with a new passphrase.
- A backup consists of a [SQLite online snapshot](https://www.sqlite.org/backup.html) encrypted in 1 MiB blocks with AES-256-GCM. MoneyFlow uses independent random salts and PBKDF2-HMAC-SHA256 with 600,000 iterations for both the app verifier and archive key derivation. The archive authenticates its version header, data length and ordered blocks. Backup verification checks authentication, application and schema IDs, SQLite integrity, foreign keys and journal balance per currency.
- A temporary plaintext snapshot with a random name is created beside the live database during these operations and removed afterward. An abrupt shutdown can leave a `.snapshot-*.tmp` file or an incomplete `.partial` archive. Treat any remnants as sensitive. Normal deletion does not guarantee secure erasure.
- A database integrity check cannot establish whether an entered amount, date or category was correct. Review restored financial records against independent statements. This release has not had an independent security audit.
