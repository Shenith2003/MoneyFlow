using System.IO;
using System.Windows;
using MoneyFlow.Infrastructure;

namespace MoneyFlow.Desktop;

public partial class App : System.Windows.Application
{
    Mutex? gate;
    internal bool Restart { get; set; }
    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        bool smoke = e.Args.Contains("--smoke");
        bool demo = smoke || e.Args.Contains("--demo");
        var folder = demo ? Path.Combine(Path.GetTempPath(), "MoneyFlow-Sample-" + Guid.NewGuid().ToString("N"))
                         : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "MoneyFlow");
        try
        {
            if (!demo)
            {
                gate = new Mutex(true, @"Global\MoneyFlow_" + System.Security.Principal.WindowsIdentity.GetCurrent().User?.Value, out bool first);
                if (!first) { MessageBox.Show("MoneyFlow is already running in this Windows session.", "MoneyFlow"); Shutdown(); return; }
            }
            Directory.CreateDirectory(folder);
            var path = Path.Combine(folder,"moneyflow.db");
            CloudAccess? cloud=null;
            var localExists=File.Exists(path) || File.Exists(path+".dpapi");
            if (!demo && (!localExists || MoneyFlow.Desktop.MainWindow.PreferDrive))
            {
                using var scratch=Ledger.CreateMemory();
                var choice=new MainWindow(scratch).ChooseStorage(localExists);
                if (!choice.Local && choice.Access==null) { Shutdown();return; }
                cloud=choice.Access;
            }
            var ticket = demo ? null : cloud?.Ticket ?? MoneyFlow.Desktop.MainWindow.VerifyStartupLock(path);
            if(!demo && ticket==null){ Shutdown(); return; }
            if(!demo && cloud==null && DatabaseProtection.RequiresMigration(path) && !DatabaseMigration.Run(path,ticket!)){ Shutdown(); return; }
            var db = cloud?.Ledger ?? new Ledger(path);
            var shell = new MainWindow(db, demo, smoke);
            if(cloud!=null)shell.AttachCloud(cloud);
            MainWindow = shell;
            if (!shell.Start(ticket)) { Shutdown(); return; }
            ShutdownMode = ShutdownMode.OnMainWindowClose;
            shell.Show();
        }
        catch (Exception ex)
        {
            if (smoke) File.WriteAllText("smoke-error.txt", ex.ToString());
            else MessageBox.Show("MoneyFlow could not open the local workspace. Check the data folder permissions and available space. Existing records have been left in place.\n\n" + ex.Message, "MoneyFlow", MessageBoxButton.OK, MessageBoxImage.Error);
            Shutdown(1);
        }
    }
    protected override void OnExit(ExitEventArgs e)
    {
        gate?.Dispose();
        base.OnExit(e);
        if(Restart && Environment.ProcessPath is string self)
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(self){UseShellExecute=false});
    }
}
