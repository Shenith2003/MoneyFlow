# Protecting and recovering MoneyFlow records

## Before entering financial data

This guide covers local mode, which works offline and keeps the live database at `%LOCALAPPDATA%\MoneyFlow\moneyflow.db`. For Cloud Mode use [Drive versions, export and recovery](GoogleDrive.md). Use a private Windows account and encrypt the system drive and removable media. Exported reports, original receipt files and files opened in other apps need separate protection.

The live database and its rollback journal pages use [SQLite3 Multiple Ciphers with ChaCha20-Poly1305](https://utelle.github.io/SQLite3MultipleCiphers/docs/ciphers/cipher_chacha20/). MoneyFlow generates a random 256-bit database key and protects it with [Windows DPAPI for the current user](https://learn.microsoft.com/en-us/dotnet/standard/security/how-to-use-data-protection). Keep `moneyflow.db`, `moneyflow.db.dpapi`, `security.dat` and any SQLite recovery files together. MoneyFlow stops if an encrypted workspace loses its key or settings. Copying these files to another Windows account is insufficient for recovery. **Make and verify a portable archive before changing Windows profiles or PCs.**

Open **Backup & restore → Set password or PIN** to require a credential at startup and after inactivity. A password needs 12 characters or more. A numeric PIN needs at least six digits. Choose a longer password for better protection. Use **Ctrl+L** to lock immediately. Enter the current credential under **Manage lock** to change it, change the timeout, or remove the lock.

The lock protects the MoneyFlow interface. On compatible Windows 11 devices you can also opt into [Windows Hello](WindowsHello.md). Idle checks run every second. A busy UI or a native dialog can delay masking. An administrator or software acting as your Windows user may still access the records. Lock Windows when leaving the computer.

## Upgrade a plaintext workspace

1. If possible, make and verify an archive in the previous version first. Close all copies of MoneyFlow. If a SQLite recovery file remains, preserve the directory and use the previous version to recover and close the original cleanly. Never delete a journal to force conversion.
2. Allow space for an encrypted copy, a temporary snapshot and the archive. Start MoneyFlow under the original Windows account. When asked to upgrade, choose a strong archive passphrase, store it safely and confirm. Cancelling leaves the plaintext database in place.
3. MoneyFlow checks the original, builds a separate encrypted copy with [SQLite VACUUM INTO](https://www.sqlite.org/lang_vacuum.html), verifies a portable backup and tests the upgraded copy before replacing the original. If conversion stops before replacement, keep all files together and retry after addressing the reported problem. MoneyFlow will refuse to open the plaintext ledger for normal use.
4. Check your records and move a verified archive to a separate drive. Old backups, previous versions and recoverable disk remnants may still contain unencrypted data. File replacement cannot guarantee secure erasure.

## Create and verify an archive

1. Open **Backup & restore → Choose folder**. Choose a private destination with free space, ideally a different physical drive. The default folder sits beside the live database and will be lost with that drive.
2. Select **Back up now**. Enter and repeat a separate passphrase of at least 12 characters. Save it in a password manager separately from the archive. MoneyFlow provides no recovery key.
3. Wait for the verified archive location. Each backup gets a new `.mfb` filename. The list shows the latest 30 versions in the selected folder. MoneyFlow does not prune older archives.
4. Select **Verify** next to an archive, or **Verify file** for another location. Enter the passphrase used for that version. A successful check shows the number of posted transactions.
5. Newly selected receipts for posted entries are copied into the encrypted database and included in the archive, up to 16 MiB each. Earlier links to external files still contain only the original path. Back up those files separately. The archive includes all profiles, journal lines, database settings and financial schedules.

For automatic backups, choose **Set schedule**, enter a passphrase and interval, then select **Enable and back up**. The first archive is created immediately. Future checks run only while MoneyFlow is open and unlocked. After downtime, the next check saves one snapshot if the interval has elapsed. The app retries a failed automatic backup after 15 minutes. Turning off the schedule removes its stored passphrase and leaves existing archives untouched. Maintain free space for a full database snapshot and archive verification.

## Automatic Google Drive backups

1. In your **local workspace** open **Backup & restore → Enable Drive backup**. Follow the [Google setup guide](GoogleDrive.md#connect-a-windows-profile) if needed. At an empty Drive workspace prompt, choose **Open existing local workspace**. You can back up without creating or migrating a cloud workspace.
2. Check the displayed Google account. Enter a dedicated backup passphrase of at least 12 characters twice. Store it separately for recovery, then choose **Enable and back up**. This covers all local profiles and embedded receipts. Keep separate copies of externally linked files.
3. Wait for **Backed up** and check **Last verified**. Each save queues a full encrypted archive. Several quick edits can share one upload. MoneyFlow downloads and checks it before confirming. The limit is 256 MiB per encrypted archive. Keep enough free space on this PC and in Drive.
4. If offline, keep working locally. MoneyFlow retries while open and unlocked. **Back up now** requests an immediate attempt. At the close warning, choose **Yes** to finish and close, **No** to retry next time, or **Cancel** to stay open. Reopen the local workspace after an interruption and check the latest verification time.
5. To recover on this or another PC, use the same client and Google account. In a local workspace choose **Backup & restore → Drive backups**, select a date and download to a new file. Verify the `.mfb` with its original backup passphrase. Follow **Restore** below to replace the workspace. A Google passkey or a Cloud Mode recovery key cannot open the archive.

If authorization expires, choose **Reconnect Google** and sign in to the original account. For a setup error, first check your Windows profile and disk access. **Reset backup settings** removes unreadable settings and the saved passphrase from this PC. Keep the original passphrase for existing archives and enable backup again.

MoneyFlow protects the saved backup passphrase and account settings with Windows DPAPI for this Windows user in the `DriveBackup` folder beside the database. The folder can also contain an encrypted archive awaiting verification. **Turn off** removes the saved backup configuration and discards a pending retry. Your local ledger and existing Drive copies remain. Each setup retains up to eight recent copies after successful cleanup. Enabling again starts a separate history. Keep an independent verified copy for long-term recovery.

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
- New `MFVAULT2` archives use an encrypted [SQLite online snapshot](https://www.sqlite.org/backup.html) with an independent, random snapshot key. AES-256-GCM protects that key and the ordered 1 MiB blocks, authenticating the header and data length. The live Windows key stays on the original PC. MoneyFlow uses independent random salts and PBKDF2-HMAC-SHA256 with 600,000 iterations for the app verifier and archive key derivation. Verification checks authentication, schema and module versions, SQLite integrity, foreign keys, journal balance per currency and embedded receipt digests.
- Older `MFVAULT1` archives require enough free memory to hold the entire database image. MoneyFlow uses [SQLite deserialization](https://www.sqlite.org/c3ref/deserialize.html) in memory and writes an encrypted temporary database. The legacy import limit is 1 GiB. For larger legacy archives, restore with the original version on a protected drive and upgrade the resulting workspace.
- An abrupt shutdown can leave an encrypted `.snapshot-*.tmp` or `.upgrade` file, or an incomplete `.partial` archive. Preserve the workspace if recovery is needed. Use only a successfully verified `.mfb` archive for restoration.
- A database integrity check cannot establish whether an entered amount, date or category was correct. Review restored financial records against independent statements. This release has not had an independent security audit.
