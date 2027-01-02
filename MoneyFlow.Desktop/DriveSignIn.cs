using System.Diagnostics;
using System.IO;
using System.Security.Cryptography;
using System.Windows.Controls;
using MoneyFlow.Application;
using MoneyFlow.Infrastructure;

namespace MoneyFlow.Desktop;

public partial class MainWindow
{
    Button PasskeyButton() => Btn(Tr("Manage Google passkeys ↗","Google passkey සකසන්න ↗"),()=>{
        if(locked || demo || smoke || Private)return;
        if(Confirm(Tr("Open Google Account in your browser? Choose your account and create or manage a passkey there. For sign-in, select Use your passkey when Google prompts you.",
            "බ්‍රවුසරයේ Google ගිණුම විවෘත කරන්නද? එහි ඔබේ ගිණුම තෝරා passkey සකසන්න. Google පිවිසීමේදී Use your passkey තෝරන්න.")))
            Process.Start(new ProcessStartInfo("https://myaccount.google.com/signinoptions/passkeys"){UseShellExecute=true});
    });

    string? ReadHelloKey(DriveUnlock shortcut)
    {
        var status=VerifyWithHello(Tr("Unlock the MoneyFlow Drive workspace","MoneyFlow Drive ගිණුම විවෘත කරන්න"));
        if(status!=ConsentStatus.Verified || locked)return null;
        try { return shortcut.Unlock(status); }
        catch(Exception ex) when(ex is IOException or UnauthorizedAccessException or CryptographicException or InvalidDataException)
        {
            Info(Tr("Windows could not read the saved key. Use your passphrase or recovery key.",
                "Windows හට සුරැකි යතුර කියවිය නොහැක. ඔබේ මුරපදය හෝ යතුර භාවිත කරන්න."));
            return null;
        }
    }

    Border DriveSignInPanel(CloudAccess access)
    {
        var shortcut=new DriveUnlock(CloudSettings,access.Identity.Subject);
        var enabled=!smoke && shortcut.Enabled;
        var button=Btn(enabled?Tr("Remove Hello unlock","Hello විවෘත කිරීම ඉවත් කරන්න"):
            Tr("Enable Windows Hello","Windows Hello සක්‍රිය කරන්න"),()=>{
            if(locked || Private || busy || smoke || demo || retryingCloudSave)return;
            if(HasLock && !PromptUnlock())return;
            if(enabled)
            {
                RequireConsent(Tr("Remove the Windows-protected key on this PC? Keep your passphrase or recovery key to open Drive next time.",
                    "මෙම PC එකෙන් Windows ආරක්ෂිත යතුර ඉවත් කරන්නද? මීළඟ වරට මුරපදය හෝ යතුර අවශ්‍යයි."));
                shortcut.Forget();
            }
            else
            {
                if(requiresSync || CloudSavePending)return;
                var secret=AskCloudSecret(false);
                if(secret==null || locked)return;
                var store=access.Store;
                var heads=store.Heads(Remote(CheckingDrive,store.VersionsAsync));
                if(heads.Length!=1 || !Remote(CheckingDrive,store.UpToDateAsync))throw new DriveException(DriveFailure.Conflict);
                using var verified=Remote(CheckingDrive,ct=>store.ReviewAsync(heads[0],secret,ct));
                if(locked)return;
                var status=VerifyWithHello(Tr("Save the MoneyFlow Drive unlock key for this Windows user",
                    "මෙම Windows පරිශීලකයා සඳහා MoneyFlow Drive යතුර සුරකින්න"));
                if(status!=ConsentStatus.Verified || locked)return;
                shortcut.Enroll(store.RecoveryKey,status);
            }
            Refresh();
        });
        button.IsEnabled=!smoke && (enabled || OperatingSystem.IsWindowsVersionAtLeast(10,0,22000));
        var reconnect=Btn(Tr("Reconnect Google","Google නැවත සම්බන්ධ කරන්න"),()=>{
            if(locked || Private || busy || smoke || demo || retryingCloudSave || writingCloud)return;
            if(HasLock && !PromptUnlock())return;
            Remote(CheckingDrive,ct=>access.Account.ReconnectAsync(access.Identity.Subject,ct));
            if(!locked && (requiresSync || CloudSavePending))SyncDrive();
        });
        return Card(Stack(Heading(Tr("Sign-in and Drive unlock","පිවිසුම හා Drive විවෘත කිරීම")),
            Txt(Tr("Google manages passkeys in your browser. Windows Hello can unlock this Drive workspace using a key protected by your Windows account on this PC. Keep your passphrase or recovery key separately.",
                "Google passkey බ්‍රවුසරයෙන් සකසන්න. මෙම PC එකේ Windows ගිණුමෙන් ආරක්ෂා කළ යතුරකින් Windows Hello හරහා Drive විවෘත කළ හැක. මුරපදය හෝ යතුර වෙනම තබාගන්න."),14,Muted),
            Row(button,reconnect,PasskeyButton())));
    }
}
