using System.IO;
using System.Windows;
using MoneyFlow.Infrastructure;

namespace MoneyFlow.Desktop;

public partial class App : System.Windows.Application
{
    Mutex? gate;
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
            var ticket = demo ? null : MoneyFlow.Desktop.MainWindow.VerifyStartupLock(path);
            if(!demo && ticket==null){ Shutdown(); return; }
            if(!demo && DatabaseProtection.RequiresMigration(path) && !DatabaseMigration.Run(path,ticket!)){ Shutdown(); return; }
            var db = new Ledger(path);
            var shell = new MainWindow(db, demo, smoke);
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
    protected override void OnExit(ExitEventArgs e) { gate?.Dispose(); base.OnExit(e); }
}
