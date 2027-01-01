using System.IO;
using System.Windows;
using System.Windows.Controls;
using Microsoft.Win32;
using MoneyFlow.Application;
using MoneyFlow.Domain;
using MoneyFlow.Infrastructure;

namespace MoneyFlow.Desktop;

public partial class MainWindow
{
    static void CheckLocalPath(string path)
    {
        if (!Path.IsPathFullyQualified(path) || new Uri(path).IsUnc ||
            new DriveInfo(Path.GetPathRoot(path)!).DriveType==DriveType.Network)
            throw new ArgumentException("Choose a file on a local drive.");
    }
    static Receipt ReadChosenReceipt(string path)
    {
        CheckLocalPath(path);
        using var file=File.OpenRead(path);
        if(file.Length is <=0 or >Receipt.MaximumBytes)throw new ArgumentException("Choose a file up to 16 MB.");
        var receipt=new Receipt(Path.GetFileName(path),new byte[(int)file.Length]);
        file.ReadExactly(receipt.Content);
        receipt.Validate();
        return receipt;
    }
    Receipt? ChooseReceipt()
    {
        var pick=new OpenFileDialog{Filter="Receipt or document|*.png;*.jpg;*.jpeg;*.pdf;*.xlsx;*.csv;*.webp"};
        return pick.ShowDialog(Host)==true?ReadChosenReceipt(pick.FileName):null;
    }
    UIElement Attachment(TextBox path)
    {
        path.IsReadOnly=true;
        return Apart(Field(Tr("Embed receipt • up to 16 MB","රිසිට්පත එක් කරන්න • උපරිම 16 MB"),path),Row(Btn("Browse",()=>{
            if(ChooseReceipt() is {} r){path.Tag=r;path.Text=r.Name;}
        }),Btn(Tr("Clear","හිස් කරන්න"),()=>{path.Clear();path.Tag=null;})));
    }
    void ShowAttachments(StackPanel list,long id)
    {
        var files=Stack();
        void Render()
        {
            files.Children.Clear();
            foreach(var item in Db.Receipts(id))
            {
                var saveCopy=Btn(Tr("Save a copy","පිටපතක් සුරකින්න"),()=>{
                    var file=Db.ReadReceipt(id,item.Id);
                    string ext=Path.GetExtension(file.Name);
                    var save=new SaveFileDialog{FileName=file.Name,DefaultExt=ext,Filter=$"Receipt|*{ext}"};
                    if(save.ShowDialog(Host)!=true)return;
                    CheckLocalPath(save.FileName);
                    if(!Path.GetExtension(save.FileName).Equals(ext,StringComparison.OrdinalIgnoreCase))
                        throw new ArgumentException("Keep the original file extension.");
                    if(!Confirm(Tr("Save an unencrypted copy outside MoneyFlow? Choose an unused file name.","සංකේතනය නොකළ පිටපතක් MoneyFlow වෙතින් පිටත සුරකින්නද? භාවිතයේ නැති ගොනු නමක් තෝරන්න.")))return;
                    using var output=new FileStream(save.FileName,FileMode.CreateNew,FileAccess.Write,FileShare.None);
                    output.Write(file.Content);
                });
                var scope=Tr("Only this transaction's attachment will change. Other entries and existing backups keep their copies.",
                    "වෙනස් වන්නේ මෙම ගනුදෙනුවේ ඇමුණුම පමණි. අනෙක් ගනුදෙනු සහ පෙර උපස්ථවල පිටපත් රඳවා ගනී.");
                var replace=Btn(Tr("Replace","ප්‍රතිස්ථාපනය"),()=>{
                    if(ChooseReceipt() is not {} next)return;
                    if(!Confirm(Tr("Replace receipt","රිසිට්පත ප්‍රතිස්ථාපනය කරන්න")+$"   #{id}\n{item.Name} → {next.Name}\n\n"+scope))return;
                    Db.ReplaceReceipt(id,item.Id,next);
                    Render();
                });
                var delete=Btn(Tr("Delete","මකන්න"),()=>{
                    if(!Confirm(Tr("Delete receipt from transaction","මෙම ගනුදෙනුවෙන් රිසිට්පත මකන්න")+$"   #{id}?\n{item.Name}\n\n"+scope+"\n"+
                        Tr("This action cannot be undone.","මෙම ක්‍රියාව ආපසු හැරවිය නොහැක.")))return;
                    Db.DeleteReceipt(id,item.Id);
                    Render();
                });
                delete.Foreground=Bad;
                Append(files,[Stack(Txt(item.Name+"  ·  "+(item.Size+1023)/1024+" KB"),Row(saveCopy,replace,delete))],8,0);
            }
        }
        Render();
        Append(list,[Apart(Heading(Tr("Receipts","රිසිට්පත්")),Btn(Tr("Attach file","ගොනුවක් එක් කරන්න"),()=>{
            if(ChooseReceipt() is not {} file)return;
            if(!Confirm(file.Name+"\n"+Tr("Keep this file with the journal and its backups?","මෙම ගොනුව ගනුදෙනුව හා උපස්ථ සමඟ සුරකින්නද?")))return;
            Db.Attach(id,file);
            Render();
        })),files],8,0);
    }
    void RemoveEntry(Journal entry)
    {
        var reason=Box(Tr("Entered by mistake","වැරදීමකින් ඇතුළත් කළා"));
        var p=entry.Data;
        var account=Db.Accounts().Single(a=>a.Id==p.AccountId);
        if(Dialog(Tr("Delete transaction #","ගනුදෙනුව මකන්න #")+entry.Id,Stack(
            Heading($"{account.Name}  ·  {Money(p.Amount,account.Currency)}"),
            Txt($"{Stamp(p.Date)}  ·  {PlanActivity(p.Kind)}  {p.Description}"),
            Txt(Tr("This cancels the entry on its original date. The original and offset remain in history. Restore it later in Transactions.",
                "මුල් දිනයේදී ගනුදෙනුව අවලංගු වේ. සටහන් දෙකම ඉතිහාසයේ පවතී. ගනුදෙනු පිටුවෙන් නැවත පිහිටුවිය හැක.")),Field("Reason",reason)),
            ()=>Db.RemoveJournal(entry.Id,Required(reason,"a reason")),Tr("Delete","මකන්න")))Refresh();
    }
    void RecoveryList(bool transfers)
    {
        var removed=Db.Removed();
        if(removed.Count==0)return;
        // The bin covers all dates, including accounts opened after the visible period.
        var all=Db.Accounts().ToDictionary(a=>a.Id);
        var items=removed.Where(r=>(!transfers||r.Original.Kind.IsTransfer())&&
            (vm.Scope.Contains(all[r.Original.AccountId])||r.Original.OtherId is long id&&vm.Scope.Contains(all[id])
            ||r.Original.Payments?.Any(x=>vm.Scope.Contains(all[x.AccountId]))==true)).ToList();
        if(items.Count==0)return;
        var rows=Stack();
        var expander=new Expander{Header=Tr("Deleted transactions • all dates","මකා දැමූ ගනුදෙනු • සියලු දින")+"  ("+items.Count+")",Content=rows};
        expander.Expanded+=(_,_)=>{
            if(rows.Children.Count!=0)return;
            foreach(var item in items)
            {
                var p=item.Original;
                var a=all[p.AccountId];
                var line=$"#{item.Id} · {Stamp(p.Date)} · {PlanActivity(p.Kind)} · {a.Name} · {Money(p.Amount,a.Currency)}";
                Append(rows,[Apart(Stack(Txt(line),Txt(item.Reason+" · "+Stamp(item.RemovedAt),12,Muted)),
                    Btn(Tr("Restore","නැවත පිහිටුවන්න"),()=>{
                        if(!Confirm(line+"\n"+Tr("Repost on the original date?","මුල් දිනයට නැවත සටහන් කරන්නද?")))return;
                        Db.RestoreJournal(item.Id);Refresh();
                    }))],8,0);
            }
        };
        Add(expander);
    }
}
