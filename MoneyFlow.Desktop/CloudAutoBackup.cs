using System.ComponentModel;
using System.IO;
using System.Net.Http;
using System.Security.Cryptography;
using System.Windows;
using MoneyFlow.Infrastructure;

namespace MoneyFlow.Desktop;

public partial class MainWindow
{
    // The ledger only exposes confirmed revisions. Keep one failed candidate
    // encrypted in RAM, including when Drive could not allocate a file ID.
    byte[]? queuedCloudEdit;
    Ledger? verifiedCloudEdit;
    CancellationTokenSource? retryCancellation;
    bool retryingCloudSave, cloudClosed, cloudClosePrompt;
    volatile bool writingCloud;
    long retryCloudAt;
    int retryDelaySeconds;
    Action? cloudStatusChanged;
    bool CloudSavePending => cloud!=null &&
        (writingCloud || retryingCloudSave || queuedCloudEdit!=null || cloud.Store.Pending);

    // Per account and device, this empty file records only that a write began.
    // A forced exit can skip Closing entirely, so mark before contacting Drive.
    static string CloudMarker(string protection) => protection+".unconfirmed";
    static void ClearCloudMarker(string protection)
    {
        try { File.Delete(CloudMarker(protection)); }
        catch(Exception ex) when(ex is IOException or UnauthorizedAccessException) { }
    }
    static T PublishToDrive<T>(string protection,Func<T> publish)
    {
        var path=CloudMarker(protection);
        if(!File.Exists(path))
        {
            using var marker=new FileStream(path,FileMode.CreateNew,FileAccess.Write,FileShare.None);
            marker.Flush(true);
        }
        var value=publish();
        ClearCloudMarker(protection);
        return value;
    }
    void WarnInterruptedCloudSave(string protection)
    {
        if(!File.Exists(CloudMarker(protection)))return;
        Info(Tr("The previous Drive backup was not confirmed before MoneyFlow closed. Check recent entries and version history before entering anything again. A change that never reached Drive cannot be recovered from this PC.",
            "MoneyFlow වැසීමට පෙර අවසන් Drive උපස්ථය තහවුරු වුණේ නැහැ. නැවත සටහන් කිරීමට පෙර මෑත ගනුදෙනු හා පිටපත් ඉතිහාසය බලන්න. Drive වෙත නොගිය වෙනසක් මෙම පරිගණකයෙන් නැවත ලබාගත නොහැක."));
        ClearCloudMarker(protection);
    }

    void SaveCloudEdit(CloudAccess access,byte[] image)
    {
        if(requiresSync || CloudSavePending || verifiedCloudEdit!=null) throw new InvalidOperationException(
            Tr("Not saved. Use Sync now before editing again.","සුරැකී නැහැ. නැවත වෙනස් කිරීමට පෙර සමමුහුර්ත කරන්න."));
        writingCloud=true;
        try
        {
            PublishToDrive(access.ProtectionPath,()=>Remote(SavingDrive,async ct=>{
                await access.Store.SaveAsync(image,ct).ConfigureAwait(false);
                return true;
            }));
            syncProblem="";
            retryDelaySeconds=0;
        }
        catch(Exception ex)
        {
            requiresSync=true;
            // Store.Pending owns the original ID and ciphertext once staged.
            // A pre-staging network failure needs its own encrypted retry.
            if(!access.Store.Pending && (RetryableCloudError(ex) || ex is DriveException {Failure:DriveFailure.Authorization}))
                queuedCloudEdit=access.Store.ExportEncrypted(image);
            CloudSaveFailed(ex);
            throw new InvalidOperationException(syncProblem,ex);
        }
        finally
        {
            writingCloud=false;
            UpdateCloudStatus();
        }
    }

    static bool RetryableCloudError(Exception ex) => ex is HttpRequestException or TimeoutException
        or OperationCanceledException or DriveException { Failure: DriveFailure.Offline or DriveFailure.Quota };

    void CloudSaveFailed(Exception ex)
    {
        requiresSync=true;
        syncProblem=FailureText(ex);
        retryCloudAt=long.MaxValue;
        if(queuedCloudEdit!=null || cloud?.Store.Pending==true)
        {
            if(RetryableCloudError(ex))
            {
                retryDelaySeconds=ex is DriveException {Failure:DriveFailure.Quota}
                    ? 120 : Math.Clamp(retryDelaySeconds*2,10,120);
                retryCloudAt=Environment.TickCount64+retryDelaySeconds*1000;
                syncProblem=Tr("Backup unconfirmed. Close the edit form and keep MoneyFlow open. It will retry automatically. Do not enter the change again. ",
                    "උපස්ථය තහවුරු වී නැහැ. පෝරමය වසා MoneyFlow විවෘතව තබන්න. නැවත ස්වයංක්‍රීයව උත්සාහ කරයි. වෙනස නැවත ඇතුළත් නොකරන්න. ")+syncProblem;
            }
            else syncProblem=Tr("Backup unconfirmed. Use Sync now before editing. ",
                "උපස්ථය තහවුරු වී නැහැ. සංස්කරණයට පෙර සමමුහුර්ත කරන්න. ")+syncProblem;
        }
        else syncProblem=Tr("Use Sync now and check your records before editing. ",
            "සංස්කරණයට පෙර සමමුහුර්ත කර සටහන් පරීක්ෂා කරන්න. ")+syncProblem;
        UpdateCloudStatus();
    }

    // Never replace a queued edit by simply loading the current remote head.
    // A pre-staging retry goes through SaveAsync with the original parent check.
    async Task<Ledger> ResumeCloudSaveAsync(CloudAccess access,CancellationToken ct)
    {
        var store=access.Store;
        if(store.Pending || queuedCloudEdit==null)
            return await store.SyncAsync(ct).ConfigureAwait(false);
        var next=store.ReadExport(queuedCloudEdit,store.RecoveryKey);
        try
        {
            var image=next.ExportImage();
            try { await store.SaveAsync(image,ct).ConfigureAwait(false); }
            finally { CryptographicOperations.ZeroMemory(image); }
            return next;
        }
        catch { next.Dispose();throw; }
    }

    void ApplyVerifiedEdit(CloudAccess access)
    {
        var next=verifiedCloudEdit!;
        queuedCloudEdit=null;
        retryDelaySeconds=0;
        ClearCloudMarker(access.ProtectionPath);
        try { AdoptCloud(next); }
        finally { verifiedCloudEdit=null;next.Dispose(); }
    }

    bool CanShowCloudEdit => !locked && !Private && !busy && !restoring && !cloudClosePrompt &&
        !cloudClosed && IsVisible && OwnedWindows.Count==0;

    async Task RetryCloudSaveAsync()
    {
        if(cloud is not {} access || retryingCloudSave || writingCloud || checkingDrive ||
            !requiresSync || !CanShowCloudEdit || verifiedCloudEdit==null &&
            (!CloudSavePending || Environment.TickCount64<retryCloudAt))return;
        retryingCloudSave=true;
        UpdateCloudStatus();
        try
        {
            if(verifiedCloudEdit==null)
            {
                using var timeout=new CancellationTokenSource(TimeSpan.FromMinutes(5));
                retryCancellation=timeout;
                var next=await Task.Run(()=>ResumeCloudSaveAsync(access,timeout.Token));
                if(cloudClosed) { next.Dispose();return; }
                queuedCloudEdit=null;
                verifiedCloudEdit=next;
                ClearCloudMarker(access.ProtectionPath);
                syncProblem="";
            }
            // Never replace an open form, expose a locked screen or re-submit
            // a successful upload while waiting to update the local view.
            if(CanShowCloudEdit) ApplyVerifiedEdit(access);
        }
        catch(Exception ex) { if(!cloudClosed) CloudSaveFailed(ex); }
        finally
        {
            retryCancellation=null;
            retryingCloudSave=false;
            UpdateCloudStatus();
        }
    }

    string CloudStatusText() => retryingCloudSave ? Tr("Retrying backup…","උපස්ථය නැවත යවමින්…") :
        CloudSavePending ? Tr("Backup unconfirmed","උපස්ථය තහවුරු වී නැහැ") :
        verifiedCloudEdit!=null ? Tr("Backup verified","උපස්ථය තහවුරු කළා") :
        requiresSync || syncProblem!="" ? Tr("Check sync","සමමුහුර්තය බලන්න") :
        Tr("Backed up","උපස්ථ කළා");

    void UpdateCloudStatus()
    {
        if(cloudClosed || Dispatcher.HasShutdownStarted)return;
        if(!Dispatcher.CheckAccess()) { Dispatcher.BeginInvoke(UpdateCloudStatus);return; }
        Title="MoneyFlow  ·  Google Drive  ·  "+CloudStatusText();
        cloudStatusChanged?.Invoke();
    }

    void CloudClosing(object? sender,CancelEventArgs e)
    {
        if(e.Cancel || cloudClosed || Dispatcher.HasShutdownStarted || locked)return;
        if(busy || cloudClosePrompt || writingCloud) { e.Cancel=true;return; }
        if(!CloudSavePending)return;
        e.Cancel=true;
        cloudClosePrompt=true;
        try
        {
            if(retryingCloudSave)
            {
                Info(Tr("Drive backup is still running. MoneyFlow will stay open while it is verified.",
                    "Drive උපස්ථය තවමත් සිදු වෙමින් පවතී. තහවුරු වන තෙක් MoneyFlow විවෘතව පවතී."));
                return;
            }
            var choice=MessageBox.Show(this,Tr(
                "Drive has not confirmed the latest backup. Closing may lose the last change.\n\nYes — Retry backup and close if verified\nNo — Review closing without a backup\nCancel — Keep MoneyFlow open",
                "අවසන් Drive උපස්ථය තහවුරු වී නැහැ. වැසුවොත් අවසන් වෙනස නැති විය හැක.\n\nYes — නැවත උත්සාහ කර තහවුරු වුණොත් වසන්න\nNo — උපස්ථය නැතිව වැසීම සලකා බලන්න\nCancel — විවෘතව තබන්න"),
                "MoneyFlow",MessageBoxButton.YesNoCancel,MessageBoxImage.Warning,MessageBoxResult.Cancel);
            if(choice==MessageBoxResult.Yes && !locked)
            {
                SyncDrive();
                e.Cancel=requiresSync || CloudSavePending;
            }
            else if(choice==MessageBoxResult.No && !locked)
                e.Cancel=!Confirm(Tr("Discard the in-memory retry and close without a verified Drive backup? Check Drive before re-entering the change.",
                    "තහවුරු කළ Drive උපස්ථයක් නැතිව නැවත යැවීමේ පිටපත ඉවත් කර වසන්නද? වෙනස නැවත ඇතුළත් කිරීමට පෙර Drive බලන්න."));
        }
        finally { cloudClosePrompt=false; }
    }
}
