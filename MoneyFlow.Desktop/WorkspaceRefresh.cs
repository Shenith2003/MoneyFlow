using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using MoneyFlow.Application;
using Microsoft.Win32;

namespace MoneyFlow.Desktop;

public partial class MainWindow
{
    // Only the newest view may render. Serializing reads bounds memory when
    // the user rapidly changes page, period, account or profile.
    readonly SemaphoreSlim snapshotGate=new(1);
    int generation;
    Task pageReady=Task.CompletedTask;
    async Task ReadPage(int request)
    {
        var scope=vm.Scope;var from=From;var to=To;var page=vm.Page;
        Add(Txt(Tr("Loading entries…","ගනුදෙනු පූරණය වෙමින් පවතී…"),14,Muted));
        try
        {
            await snapshotGate.WaitAsync();
            try
            {
                if(request!=generation)return;
                var (data,summary)=await Task.Run(()=>{
                    var snapshot=Db.Snapshot(from,to);
                    return (snapshot,Summary.Calculate(scope,snapshot.Accounts,snapshot.History));
                });
                if(request!=generation||Private||Dispatcher.HasShutdownStarted)return;
                Body.Children.Clear();
                switch(page)
                {
                    case "Dashboard": Dashboard(summary,data.Accounts); break;
                    case "Reports": Reports(summary,data); break;
                    default: Transactions(page=="Transfers",data); break;
                }
            }
            finally{snapshotGate.Release();}
        }
        catch(Exception ex)
        {
            if(request!=generation)return;
            if(smoke)throw;
            Body.Children.Clear();
            Add(Empty(Tr("Could not load this view","මෙම පිටුව පූරණය කළ නොහැක"),ex.Message,Tr("Retry","නැවත උත්සාහ කරන්න"),Refresh));
        }
    }
    DateTime displayedDate=DateTime.Today;
    bool themeChanged;
    void WatchSystem()
    {
        var timer=new DispatcherTimer(DispatcherPriority.Background){Interval=TimeSpan.FromSeconds(15)};
        void Changed(object? sender,UserPreferenceChangedEventArgs args)
        {
            if(!Dispatcher.HasShutdownStarted)Dispatcher.BeginInvoke(()=>themeChanged=true);
        }
        SystemEvents.UserPreferenceChanged+=Changed;
        timer.Tick+=(_,_)=>{
            if(navHost.Visibility!=Visibility.Visible||locked||busy||restoring||!IsActive||OwnedWindows.Count>0||vm.Page is "Settings" or "Backup" or "Assistant")return;
            if(themeChanged||DateTime.Today!=displayedDate)Safe(Refresh);
        };
        timer.Start();
        Closed+=(_,_)=>{generation++;timer.Stop();SystemEvents.UserPreferenceChanged-=Changed;};
    }
    void CoverWorkspace()
    {
        navHost.Visibility=headerHost.Visibility=Visibility.Collapsed;
        nav.Content=null;headerHost.Child=null;
        var panel=Stack(Logo(),Heading(Tr("Privacy mode","පෞද්ගලිකත්ව ප්‍රකාරය")),
            Txt(Tr("Your records are hidden. Press Ctrl+H to show them again.","ඔබේ සටහන් සඟවා ඇත. නැවත පෙන්වීමට Ctrl+H ඔබන්න."),14,Muted),
            Row(Btn(Tr("Show workspace","ගිණුම් පෙන්වන්න"),HideAmounts,true)));
        if(HasLock)Append(panel,[Btn(Tr("Lock now","අගුලු දමන්න"),LockSession)],10,0);
        var card=Card(panel);card.MaxWidth=460;card.Margin=new Thickness(0,70,0,0);
        Add(card);
    }
}
