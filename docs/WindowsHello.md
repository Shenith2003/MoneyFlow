# Windows Hello and the MoneyFlow app lock

## Enable the lock

1. Open **Backup & restore → Set password or PIN**. Choose an app password of at least 12 characters or a numeric PIN of at least six digits. Select an idle interval and save.
2. Keep the app credential in a secure place. The archive passphrase is a separate credential. Make and verify a portable backup before relying on the lock.
3. On a Windows 11 PC with [Windows Hello configured for your Windows account](https://support.microsoft.com/en-us/windows/configure-windows-hello-dae28983-8242-bb2a-d3d1-87c9d265a5f0), choose **Enable Windows Hello**. Confirm the current MoneyFlow app password or PIN. Complete the Windows verification dialog. Enabling the option requires successful verification.
4. Press **Ctrl+L** or choose **Lock now**. Use **Use Windows Hello** on the MoneyFlow unlock screen or enter the app credential. The Windows verification dialog appears only when you request it.

The supported desktop verification API requires [Windows build 22000 or later](https://learn.microsoft.com/en-us/windows/win32/api/userconsentverifierinterop/nf-userconsentverifierinterop-iuserconsentverifierinterop-requestverificationforwindowasync). Windows 10 uses the MoneyFlow password or PIN. Windows may offer its own PIN, fingerprint or face verification depending on the device and policy. A cancelled, unavailable or unsuccessful verification keeps the app locked. Use the app password or PIN if Windows Hello is unavailable.

## Disable or change settings

Choose **Disable Windows Hello** and confirm the current MoneyFlow credential. You can do this even if Hello stops working. **Manage lock** lets you change the app password and timeout. Removing the app lock also removes the Hello opt-in. Bringing an archive to a different Windows user does not carry over these local lock settings.

## Protection and recovery

MoneyFlow checks the app lock before opening the regular ledger at startup. When upgrading an older workspace, MoneyFlow checks for an expired unlock before creating the migration backup and before showing the ledger. If the startup took longer than your lock interval, you may be asked to unlock again.

The idle timer monitors input within MoneyFlow. A delayed first click cannot reset an expired session. The Windows verification prompt is associated with the MoneyFlow window through [Microsoft's desktop interop API](https://learn.microsoft.com/en-us/windows/apps/develop/ui/display-ui-objects). The app receives a verification result and never asks for biometric samples or the Windows Hello PIN itself.

This lock controls the user interface. It does not guard against a malicious program or administrator with access to the same Windows profile. Protect the Windows account, lock Windows when leaving the computer, and encrypt storage containing exports or attachments. Certain native Windows dialogs, an unresponsive application, and a busy UI thread can delay or limit in-app masking.

MoneyFlow stores its app credential verifier and the Hello choice in the Windows-user-protected `security.dat` file. New encrypted workspaces require this file even if you leave the app lock off. Preserve it together with `moneyflow.db` and `moneyflow.db.dpapi`. If the settings cannot be read, keep the entire folder intact. Use the original Windows profile and see [backup and recovery](Backup.md) for recovery into a fresh Windows account. Losing the app credential prevents changing lock settings, even if Windows Hello can still unlock the app.

## Acceptance checks

Use an isolated test profile. Test Windows 10 fallback, Windows 11 with and without Hello configured, successful verification, cancelling, disabling Hello, changing credentials, submitting the first click after an idle interval, and closing the unlock prompt. Automated tests use a controlled consent adapter. They cannot verify an actual sensor or device policy.

From the source checkout, run `./scripts/Check-WindowsHello.ps1` to check availability without a verification prompt. With a consenting user at the device, run `dotnet run --project tools/HelloProbe -c Release -- --interactive` to request one real Windows verification using the same desktop broker. The probe opens no ledger and does not change lock settings. Exit code zero means that Windows returned Verified. Cancellation or failure is a nonzero exit.
