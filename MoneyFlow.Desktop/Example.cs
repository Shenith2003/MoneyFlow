using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using MoneyFlow.Domain;
using MoneyFlow.Infrastructure;

namespace MoneyFlow.Desktop;

public partial class MainWindow
{
    // Called exclusively on an isolated temporary database in --demo or --smoke.
    void PopulateExample()
    {
        if(!demo||Db.Profiles().Count!=0) throw new InvalidOperationException("Demo mode requires a fresh temporary workspace.");
        var profile=Db.CreateProfile("Personal",false);
        Db.CreateProfile("Studio",true);
        var today=DateTime.Today;var start=new DateTime(today.Year,today.Month,1);
        var bank=Db.CreateAccount(new("Current account",AccountKind.Current,profile,Created:start.AddMonths(-4)),7_000_000);
        var wallet=Db.CreateAccount(new("Daily wallet",AccountKind.Wallet,profile,Created:start.AddMonths(-4)),2_500_000);
        var jar=Db.CreateAccount(new("New computer",AccountKind.PiggyBank,profile,Created:start.AddMonths(-3),Sealed:true,Restricted:true,Target:15_000_000,TargetDate:today.AddMonths(4)),5_500_000);
        Db.CreateAccount(new("Emergency fund",AccountKind.Emergency,profile,Created:start.AddMonths(-4),Restricted:true,Target:8_000_000),3_000_000);
        var lines=new List<Posting>();
        for(int i=0;i<8;i++)
        {
            var day=start.AddDays((today-start).Days*i/8);
            if(i%2==0||i==7)lines.Add(new(Kind.Income,bank,new long[]{3600000,0,2600000,0,1600000,0,4200000,900000}[i],day,Category:"Sales",Description:"Studio payment"));
            lines.Add(new(Kind.Expense,bank,new long[]{1410000,600000,1200000,870000,1050000,955000,1510000,486000}[i],day,Category:"Household",Description:"Household expenses"));
        }
        lines.Add(new(Kind.SavingsDeposit,wallet,500000,today,jar,Description:"New computer savings"));
        lines.Add(new(Kind.Expense,wallet,125000,today,Category:"Transport",Description:"Train tickets"));
        lines.Add(new(Kind.Expense,bank,687500,today,Category:"Groceries",Description:"Weekly groceries"));
        Db.PostBatch(lines);
        Plans.Add(new(PlanType.Bill,"Electricity",profile,"LKR",new(today.AddDays(2),565000,Cycle.Monthly),[]));
        Plans.Add(new(PlanType.Subscription,"Internet",profile,"LKR",new(today.AddDays(4),375000,Cycle.Monthly),[]));
        Plans.Add(new(PlanType.Goal,"Computer",profile,"LKR",new(today,15000000,Cycle.Once,today.AddMonths(4)),[jar]));
        Db.Set("theme","Light");
    }
    int dialogCount;
    void CaptureDialog(Window window)
    {
        if (releaseForm is { } submit)
        {
            releaseForm = null;
            window.ContentRendered += (_, _) => submit(window);
            return;
        }
        window.ContentRendered+=(_,_)=>{
            var panel=(FrameworkElement)window.Content;
            var bitmap=new RenderTargetBitmap((int)panel.ActualWidth,(int)panel.ActualHeight,96,96,PixelFormats.Pbgra32);
            bitmap.Render(panel);
            var encoder=new PngBitmapEncoder();encoder.Frames.Add(BitmapFrame.Create(bitmap));
            using var stream=File.Create(Path.Combine(Environment.CurrentDirectory,"artifacts","smoke",$"Dialog{++dialogCount}.png"));
            encoder.Save(stream);window.DialogResult=false;
        };
    }
    void ExerciseDialogs()
    {
        var records=Db.History().Count;var before=dialogCount;
        Transfer(null,Accounts().First(x=>x.Physical));
        NewEntry(Kind.Expense);
        NewEntry(Kind.Split);
        EditAccount(null,true);
        Counter();
        CountAccount(Accounts().First(x=>x.Sealed),true);
        ManageCategories(Db.Profiles().First().Id);
        JournalDetail(Db.History().First(j=>j.Data.Kind==Kind.Expense),Db.Accounts().ToDictionary(a=>a.Id));
        var bill=Plans.All().First(p=>p.Type==PlanType.Bill);
        NewBill();
        EditBill(null,true);
        EditBill(bill);
        PayCycle(Plans.Unpaid(bill,Plans.Payments())!);
        NewLoan();
        ReviewClear(null);
        if(dialogCount-before!=14||records!=Db.History().Count)throw new Exception("Dialog cancellation check failed.");
    }
    async Task ExerciseHistoricalRecovery()
    {
        if(!smoke||!demo)throw new InvalidOperationException("This check requires a fresh sample workspace.");
        var id=Db.CreateAccount(new("Temporary sample",AccountKind.Wallet,Db.Profiles().First().Id,Created:DateTime.Today),1000);
        var document=new Receipt("sample.csv","example,1.25"u8.ToArray());
        var expense=Db.Post(new Posting(Kind.Expense,id,125,DateTime.Now,Category:"Food / Drinks",Attachment:document.Name){NewReceipt=document});
        var record=Db.History().Single(j=>j.Id==expense);
        SubmitSampleForm(()=>RemoveEntry(record),_=>{},Tr("Delete","මකන්න"));
        if(!Db.DeletedEntryIds().Contains(expense) || Db.Accounts().Single(a=>a.Id==id).Balance!=1000)
            throw new InvalidOperationException("Delete did not offset the sample expense.");
        vm.From=DateTime.Today.AddMonths(-1);vm.To=DateTime.Today.AddTicks(-1);vm.SetPeriod("Custom range");
        Go("Transactions");await pageReady;
        var bin=Body.Children.OfType<System.Windows.Controls.Expander>().Single();
        bin.IsExpanded=true;UpdateLayout();
        var replacement=Db.RestoreJournal(expense);
        var attachment=Db.Receipts(replacement).Single();
        if(!Db.ReadReceipt(replacement,attachment.Id).Content.SequenceEqual(document.Content)
            || Db.Accounts().Single(a=>a.Id==id).Balance!=875 || Db.Removed().Count!=0)
            throw new Exception("Receipt recovery or wallet balance was incorrect.");
        vm.SetPeriod("This month");Db.Verify();
    }
    async void RunSmoke()
    {
        var root=Path.Combine(Environment.CurrentDirectory,"artifacts","smoke");Directory.CreateDirectory(root);
        try
        {
            WindowState=WindowState.Normal;Width=1360;Height=900;
            CheckFullScreen();
            using (var scratch=MoneyFlow.Infrastructure.Ledger.CreateMemory())
                new MainWindow(scratch).ChooseStorage(false,root);
            await CheckCloudPanel(root);
            ApplyTheme();
            async Task Capture(string name)
            {
                await pageReady;
                await Dispatcher.InvokeAsync(()=>UpdateLayout(),DispatcherPriority.ApplicationIdle);
                var bitmap=new RenderTargetBitmap((int)main.ActualWidth,(int)main.ActualHeight,96,96,PixelFormats.Pbgra32);
                bitmap.Render(main);
                var encoder=new PngBitmapEncoder();encoder.Frames.Add(BitmapFrame.Create(bitmap));
                using var file=File.Create(Path.Combine(root,name+".png"));encoder.Save(file);
            }
            Welcome();await Capture("Welcome");
            foreach(var p in Pages){Go(p.Key);await Capture(p.Key);CheckDisplayLayouts(root);}
            foreach(var name in ReportNames){ report=name;Go("Reports");await pageReady;UpdateLayout();}
            ExerciseDialogs();
            Db.Verify();CheckReportPdf(root);
            var ocrStatus=await OfflineOcr.SmokeAsync();
            Db.Set("theme","Dark");Db.Set("language","සිංහල");vm.Load();ApplyTheme();
            Width=1050;Height=740;Go("Dashboard");await Capture("Sinhala");
            if(!dark||!Sinhala)throw new Exception("Language or theme was not applied.");
            foreach(var p in Pages){Go(p.Key);await Capture("si-"+p.Key);CheckDisplayLayouts(root);}
            foreach(var name in ReportNames){report=name;Go("Reports");await pageReady;UpdateLayout();}
            ExerciseDialogs();
            await ExerciseHistoricalRecovery();
            await ExerciseReleaseChecks();
            Go("Transactions");var pending=pageReady;
            vm.Private=true;Go("Dashboard");await pending;await Capture("Privacy");
            if(Body.Children.Count!=1||nav.Content!=null||headerHost.Child!=null)throw new Exception("Private view revealed financial details.");
            if(Money(1000).Contains("10"))throw new Exception("Privacy masking failed.");
            File.WriteAllText(Path.Combine(root,"result.txt"),$"PASS • {Pages.Length} pages and {ReportNames.Length} reports in both English and Sinhala • {layoutsChecked} logical display layouts at 125% and 150% • keyboard and accessibility labels • multi-page PDF • startup protection and encrypted archive restore • {dialogCount} dialog cancellation checks • {ocrStatus} • historical receipt recovery • bilingual draft and cash counter submissions • regional statements, savings reversals and currency exchange • privacy • dark and light");
            System.Windows.Application.Current.Shutdown(0);
        }
        catch(Exception ex){File.WriteAllText(Path.Combine(root,"result.txt"),ex.ToString());System.Windows.Application.Current.Shutdown(1);}
    }
}
