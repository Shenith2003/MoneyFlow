# MoneyFlow and Google Drive

Both automatic Drive backups and Cloud Mode need a dedicated **MoneyFlow** Google Cloud project and a **Desktop app** OAuth client. Each person grants access in their own browser. Keep the same project and client configuration available when moving to another PC. A different Google account or application identity can present an empty storage area even when the original workspace still exists. Stop and check the account and client before starting a new workspace.

| What you want | Where to start |
| --- | --- |
| Work offline and send encrypted copies to Drive | [Backup & restore → Enable Drive backup](Backup.md#automatic-google-drive-backups) in the local workspace |
| Open the same Drive workspace on multiple PCs | **Settings → Cloud & account → Review migration** on the original PC before creating a blank Drive workspace |
| Recover a local backup from Drive | **Backup & restore → Drive backups** in a local workspace, then **Restore file** |

An empty Drive workspace can still have backups. Choose **Open existing local workspace** to use them. Automatic backups have their own history and passphrase. They leave the cloud workspace available for migration.

## One-time setup for the project owner

1. In [Google Cloud Console](https://console.cloud.google.com/projectcreate), create a new project for MoneyFlow, record its project ID privately and select that project. Keep it separate from EquityFlow, JPfromzero, service accounts and unrelated clients. Keep billing disabled and stay on the no-cost Standard Tier. If the organization requires paid enrollment, stop and contact its administrator. [Project setup](https://developers.google.com/workspace/guides/create-project) and [Drive usage limits](https://developers.google.com/workspace/drive/api/guides/limits) explain the options.
2. Open **APIs & Services → Library → [Google Drive API](https://console.cloud.google.com/apis/library/drive.googleapis.com)**. Check the selected project, click **Enable** and confirm the API appears under **Enabled APIs & services**. [Google's API setup guide](https://developers.google.com/workspace/guides/enable-apis) covers this step.
3. Open **[Google Auth Platform → Branding](https://console.cloud.google.com/auth/branding)**. Choose **Get started** if prompted. Use **MoneyFlow** as the name, provide monitored support and developer contact email addresses, select the audience, review Google's user data policy and finish setup. For personal Gmail accounts select **External**. **Internal** is for eligible Google Workspace organizations whose members are the only users. [Consent screen setup](https://developers.google.com/workspace/guides/configure-oauth-consent)
4. In **Audience**, keep an external pilot in **Testing**. Under **Test users → Add users**, add only authorized accounts, then save. Google limits testing to 100 test users. With Drive access, external testing grants and refresh tokens expire after seven days. Reconnect when prompted. Before general availability, review the branding, applicable privacy policy, owned domains and verification requirements. Only an authorized owner should publish the consent screen. [Google's audience rules](https://support.google.com/cloud/answer/15549945)
5. Under **Data Access → Add or remove scopes**, select only the following entries, click **Update**, then **Save**. Use the manual scope field if necessary. Confirm the list again before sign-in.

   | Scope | Use |
   | --- | --- |
   | `openid` | Identify the account by its stable Google subject. |
   | `https://www.googleapis.com/auth/userinfo.email` | Display and check the verified email address. The sign-in request uses the equivalent `email` scope. |
   | `https://www.googleapis.com/auth/drive.appdata` | Read and write app-specific data and check storage usage. |

6. Open **[Clients](https://console.cloud.google.com/auth/clients) → Create client → Desktop app**. Enter **MoneyFlow Windows**, create it and download its JSON configuration. Keep it in a private location outside Git, installer inputs, shared folders and support tickets. Avoid web clients, API keys and custom redirect URLs. The app opens the system browser with PKCE and receives the result on a temporary loopback port. [Desktop client setup](https://developers.google.com/workspace/guides/create-credentials#desktop-app) and [Google's installed-app flow](https://developers.google.com/identity/protocols/oauth2/native-app)

## Moving a pilot to production

Keep the same project, Desktop client and three scopes. In **Branding**, save a public homepage that links to a privacy policy and register the host under **Authorized domains**. A project owner or editor should [verify site ownership](https://support.google.com/webmasters/answer/9008080) with the same Google account. Keep the verification tag on the site. In **Audience**, select **Publish app** once the app is ready for external accounts, then check for **In production**.

Check **Verification Center** for both data access and branding. The two reviews are separate. For the consent screen to display the app name, run **Verify branding**, address any issues and use **Publish branding** when Google approves it. Follow any propagation delay shown by Google before retrying. See [Google's brand verification guide](https://developers.google.com/identity/protocols/oauth2/production-readiness/brand-verification).

New production grants avoid the seven-day testing limit. An existing test grant may still require one more sign-in. If prompted, use the same Google account and client to reopen the existing workspace. There is no need to migrate it again. Keep your recovery key and passphrase. Google can still [invalidate a refresh token](https://developers.google.com/identity/protocols/oauth2#expiration), for example after revocation or prolonged inactivity.

## Connect a Windows profile

Select the Desktop client JSON when prompted. To open Cloud Mode, choose **Sign in with Google** on startup or **Settings → Cloud & account → Connect Google Drive** to restart at sign-in. Confirm the app name, account and requested permissions in Google's browser window. Cancel if asked for access to ordinary Drive files, contacts, Gmail or unrelated services. Verify the email in MoneyFlow. Keep your passphrase and recovery key separately from Google and the client JSON.

For [Google passkeys and Windows Hello](WindowsHello.md#google-sign-in-and-drive-unlock), Google handles browser sign-in and MoneyFlow handles workspace decryption. Enabling Hello for Drive on Windows 11 stores a Windows-protected copy of the recovery key on this PC. Use **Remove Hello unlock** or disconnect Google to remove that copy.

The client configuration and refresh session are protected separately with [Windows DPAPI for the current user](https://learn.microsoft.com/en-us/dotnet/api/system.security.cryptography.dataprotectionscope). The original downloaded JSON remains wherever you saved it. Protect the Windows profile and never share the client file, refresh tokens, authorization codes, browser return URLs or passphrase. Do not copy DPAPI files between PCs.

**Disconnect** removes the local sign-in session and requests revocation from Google. The client configuration remains available. If offline or revocation fails, check [Google Account connections](https://myaccount.google.com/connections) and remove the grant there. Reauthorization may be required on other PCs. This does not sign out of Google in the system browser. Confirm the selected Google account on every switch.

## Save, restore and switch in Cloud Mode

1. **New account.** Confirm the email. Choose and repeat a private passphrase of at least 12 characters. Store the recovery key securely. Anyone with the encrypted files and the key could read the financial records. No developer can recover a forgotten key and passphrase.
2. **Local migration.** On the original PC use **Settings → Review migration** before creating a blank Drive workspace. Select the MoneyFlow client, sign in and verify the destination. Review all profiles, account and journal counts, per-currency net balances and the account checksum. Cancel to keep everything local. **Encrypt & migrate** works only with an empty Drive workspace. The app downloads the result, compares the full snapshot digest, reopens it in memory, checks journal consistency and compares counts and balances before restarting. The original database, key, attachments and backups remain untouched. External linked files need separate handling. Changes to the original after migration do not sync with Drive.
3. **Saving.** A change becomes visible after a successful read-back. See **Settings** or **Backup & restore** for status and the last verified time. While active, the app periodically checks for a different version. If the connection drops, close the edit form and keep MoneyFlow open and unlocked. The app retries in memory, including if it could not get a file ID. You can also choose **Sync now**. If warned when closing, retry or stay open. Forcing a close or discarding the retry can lose the last change. If a save was interrupted, check recent entries and version history before re-entering a payment. Drive may have received it.
4. **Concurrent changes.** A stale device cannot replace a newer version. If two devices write in parallel, both copies survive. Reopen, preview the conflicting versions and confirm the one that should become current. Changes do not merge. Compare them and enter any missing transactions once. Resolving a conflict creates another version. Each copy needs the passphrase or recovery key used to encrypt it.
5. **Recovery.** On a second PC use the same MoneyFlow OAuth client and Google account. Enter the original cloud passphrase or the full recovery key. Use **Recover a Drive version** from the signed-in startup screen or **Version history** in the app to preview and restore an earlier copy. **Back up now** adds a verified version. After successful cleanup the last eight snapshots are retained. Quota errors or failed cleanup can temporarily leave more. Earlier versions can contain records later removed from the active view.
6. **Explicit export.** Choose **Export encrypted** to save a new `.mfcloud` file at your chosen destination. Recover with **Restore export** in the original Google account and the original key. You may create an empty workspace first if the Drive copies are gone. Confirm the preview before publishing a restored version. Local `.mfb` backups use a separate format. Restore one in local mode first and use the migration wizard.
7. **Switch accounts.** Finish sync, then use **Disconnect / switch**. The app closes the current workspace and returns to Google sign-in. Choose another Google account in the browser. Select **Open existing local workspace** if needed. Windows lock and Hello settings are per device and per Google identity.

## Privacy and limits

- In Cloud Mode the database, SQLite temporary tables and unconfirmed edits live in memory. Machine settings, protected OAuth configuration, Windows lock settings, optional Windows-protected unlock keys and markers for workspace mode and unconfirmed saves sit under `%LOCALAPPDATA%\MoneyFlow Cloud`. Original local data remains after migration. Local backup staging, explicit exports, original attachments, printed documents, OS paging, crash dumps and hibernation are separate. Keep the device protected.
- Every version contains a complete serialized database. MoneyFlow uses the platform AES-256-GCM implementation, a fresh random nonce for each snapshot and a PBKDF2-HMAC-SHA256 key derived with a random workspace salt and 600,000 iterations. The recovery key is the encoded decryption key. It is never included in an upload. The authenticated context binds the MoneyFlow schema version, hashed Google subject, parent identifiers and Drive file ID. EquityFlow must use its own project and a distinct namespace. Do not reuse its configuration.
- Cloud Mode needs connectivity and enough RAM for multiple copies of the database. It has no offline financial cache. Each save uploads and downloads a full encrypted snapshot. For large workspaces this can be slow or consume significant bandwidth. Pilot with representative sample data first.

- Drive holds encrypted snapshots in the signed-in account's hidden [application data folder](https://developers.google.com/workspace/drive/api/guides/appdata). MoneyFlow v1 uses the `mf-v1-` prefix. Google can observe metadata such as opaque names, file sizes and times. These objects do not appear in ordinary Drive folders. Deleting hidden app data or removing the app through Drive can permanently remove the cloud copy. Keep a separate verified encrypted export before doing either.
- The per-object encrypted size limit is **256 MiB**, including encryption overhead. The reported quota comes from [Drive storageQuota](https://developers.google.com/workspace/drive/api/reference/rest/v3/about). Usage includes other Google services and may reflect pooled organization storage. An omitted limit means Google did not supply a fixed limit.
- Each new snapshot needs room while previous copies still exist. If storage is full, free space safely and retry. If a request limit is reached, wait before retrying. Keep billing and the Scaled Tier off. The app cannot reserve quota for other devices.
- The transport uses [pre-generated file IDs](https://developers.google.com/workspace/drive/api/guides/create-file) and [multipart or resumable uploads](https://developers.google.com/workspace/drive/api/guides/manage-uploads). A retry that encounters an existing ID must match the encrypted bytes and name. A failed or pending upload is not confirmation of a save.

## Live acceptance checklist

Run these checks only with approved test accounts and synthetic records. These are instructions for verification, not a record of successful live tests.

1. Configure the same dedicated client on two isolated Windows profiles. Connect profile A to a test account. Check the consent scopes, verified email and quota.
2. Create a synthetic LKR wallet with 10,000. Record a 5,401 bill, pay 4,025 and apply a 1,376 discount. Confirm sync completes. Reopen on profile B with the same Google account and workspace secret. Verify the closed bill, 4,025 expense, 5,975 wallet balance, journal count and **Check integrity** result.
3. Use a wrong passphrase and confirm the records stay inaccessible. Disconnect and switch to a second authorized test account. Verify the first user's records never appear. Reconnect to the original account and confirm the first workspace remains intact.
4. Disconnect the network during a save. Confirm the pending or failed state, reconnect, retry, then verify a single payment from the second profile. Exercise concurrent edits on the two profiles and check that no newer change is silently replaced.
5. Use a separate synthetic local workspace to check migration consent, counts, balances, checksums and restoration. Confirm the local original remains. Recover from an encrypted backup in isolation before relying on Cloud Mode.
6. Enable Drive backup in an isolated local workspace. Edit while offline, close with retry deferred and reopen. Reconnect and wait for **Backed up**. Download and verify the archive, restore in isolation and compare the balance. Confirm Cloud Mode history stays separate.

Record only the build identifier, redacted test outcomes and necessary remediation. Leave account identifiers, files, payment details, credentials and browser return data out of diagnostics and Git.
