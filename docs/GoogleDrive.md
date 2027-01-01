# MoneyFlow and Google Drive

Cloud Mode needs a dedicated **MoneyFlow** Google Cloud project and a **Desktop app** OAuth client. Each person grants access in their own browser. Keep the same project and client configuration available when moving to another PC. A different Google account or application identity can present an empty storage area even when the original workspace still exists. Stop and check the account and client before starting a new workspace.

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

## Connect a Windows profile

Open **Cloud & Account**, select the downloaded desktop client JSON on that PC and choose **Connect**. Confirm the app name, account and requested permissions in Google's browser window. Grant the three permissions above. Cancel if asked for access to ordinary Drive files, contacts, Gmail or unrelated services. Return to MoneyFlow and verify the displayed address. Signing in to Google and unlocking the encrypted workspace are separate steps. Keep the workspace recovery information independent of the client JSON and Google account.

The client configuration and refresh session are protected separately with [Windows DPAPI for the current user](https://learn.microsoft.com/en-us/dotnet/api/system.security.cryptography.dataprotectionscope). The original downloaded JSON remains wherever you saved it. Protect the Windows profile and never share the client file, refresh tokens, authorization codes, browser return URLs or passphrase. Do not copy DPAPI files between PCs.

**Disconnect** removes the local sign-in session and requests revocation from Google. The client configuration remains available. If offline or revocation fails, check [Google Account connections](https://myaccount.google.com/connections) and remove the grant there. Reauthorization may be required on other PCs. This does not sign out of Google in the system browser. Confirm the selected Google account on every switch.

## Privacy and limits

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

Record only the build identifier, redacted test outcomes and necessary remediation. Leave account identifiers, files, payment details, credentials and browser return data out of diagnostics and Git.
