using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using MoneyFlow.Application;
using MoneyFlow.Infrastructure;
using System.IO;
using System.Security.Cryptography;

namespace MoneyFlow.Desktop;

// Deliberately separate from the normal startup, credentials, settings and database.
// Requests one Windows consent result. Exit 0 only for an actual Verified result.
static class Program
{
    [STAThread]
    static int Main(string[] args)
    {
        if (args.Length != 1 || args[0] != "--interactive") return 2;
        var app=new System.Windows.Application{ShutdownMode=ShutdownMode.OnExplicitShutdown};
        var note=new TextBlock {Text="Confirm the test in Windows Security. This test cannot open your financial records.",
            TextWrapping=TextWrapping.Wrap, FontSize=16,Margin=new Thickness(22)};
        var window=new Window {Title="MoneyFlow • Windows Hello test",Content=note, Width=460,
            SizeToContent=SizeToContent.Height, WindowStartupLocation=WindowStartupLocation.CenterScreen};
        var started=false;
        var done=false;
        window.Closed+=(_,_)=>{ if(!done)app.Shutdown(3); };
        window.ContentRendered+=async (_,_)=>{
            if(started)return;
            started=true;
            var result=await WindowsHello.Broker.RequestAsync(true,new WindowInteropHelper(window).Handle,
                "MoneyFlow sign-in test only. No financial data will be opened.");
            var verified=result==ConsentStatus.Verified;
            if(verified)
            {
                var folder=Directory.CreateTempSubdirectory("MoneyFlow-Hello-Probe-");
                try
                {
                    var key="MFKEY1-"+Convert.ToBase64String(RandomNumberGenerator.GetBytes(32));
                    var local=new DriveUnlock(folder.FullName,"synthetic-user");
                    local.Enroll(key,result);
                    verified=local.Unlock(result)==key;
                    local.Forget();
                }
                catch { verified=false; }
                finally { folder.Delete(true); }
            }
            note.Text=verified?"Windows Hello verified. The test is complete.":WindowsHello.Explain(result,false);
            await Task.Delay(1600);
            done=true;
            app.Shutdown(verified?0:result==ConsentStatus.Cancelled?4:5);
        };
        return app.Run(window);
    }
}
