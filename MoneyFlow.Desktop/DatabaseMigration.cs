using System.Windows;
using System.Windows.Controls;
using Microsoft.Win32;
using MoneyFlow.Infrastructure;

namespace MoneyFlow.Desktop;

static class DatabaseMigration
{
    public static bool Run(string path,MainWindow.StartupTicket ticket)
    {
        var body=new StackPanel{Margin=new Thickness(24)};
        var window=new Window{Title="MoneyFlow   ·   Protect workspace",Width=550,MaxHeight=SystemParameters.WorkArea.Height,
            SizeToContent=SizeToContent.Height,WindowStartupLocation=WindowStartupLocation.CenterScreen,
            Content=new ScrollViewer{Content=body,VerticalScrollBarVisibility=ScrollBarVisibility.Auto}};
        var language=new ComboBox{ItemsSource=new[]{"English","සිංහල"},SelectedIndex=0,HorizontalAlignment=HorizontalAlignment.Right};
        var title=new TextBlock{FontSize=22,FontWeight=FontWeights.SemiBold,TextWrapping=TextWrapping.Wrap};
        var text=new TextBlock{TextWrapping=TextWrapping.Wrap};
        var folder=new TextBlock{TextWrapping=TextWrapping.Wrap};
        var label=new TextBlock{TextWrapping=TextWrapping.Wrap};
        var first=new PasswordBox();
        var again=new PasswordBox();
        var repeat=new TextBlock();
        var browse=new Button();
        var apply=new Button();
        var cancel=new Button{IsCancel=true};
        var feedback=new TextBlock{TextWrapping=TextWrapping.Wrap};
        foreach(var control in new FrameworkElement[]{language,title,text,browse,folder,label,first,repeat,again,feedback,apply,cancel})
        {
            control.Margin=new Thickness(0,4,0,4);
            if(control is Control c)c.Padding=new Thickness(10,6,10,6);
            body.Children.Add(control);
        }
        string L(string en,string si)=>language.SelectedIndex==1?si:en;
        void Translate()
        {
            title.Text=L("Encrypt your existing workspace","දැනට ඇති දත්ත සංකේතනය කරන්න");
            text.Text=L("MoneyFlow will verify a password-protected backup before converting your ledger. This PC will use your Windows account to open the encrypted database. Keep the backup and its password separately so you can recover on another PC.",
                "දත්ත සංකේතනයට පෙර මුරපදයකින් ආරක්ෂිත උපස්ථය සත්‍යාපනය කෙරේ. මෙම පරිගණකයේ දත්ත විවෘත කිරීමට ඔබේ Windows ගිණුම අවශ්‍යයි. වෙනත් පරිගණකයක දත්ත ලබාගැනීමට උපස්ථය සහ මුරපදය වෙන වෙනම සුරකින්න.");
            browse.Content=L("Choose backup folder…","උපස්ථ ෆෝල්ඩරය තෝරන්න…");
            label.Text=L("New backup password (at least 12 characters)","නව උපස්ථ මුරපදය (අවම අක්ෂර 12)");
            repeat.Text=L("Repeat password","මුරපදය නැවත ඇතුළත් කරන්න");
            apply.Content=L("Back up and encrypt","උපස්ථ කර සංකේතනය කරන්න");
            cancel.Content=L("Exit","වසා දමන්න");
        }
        Translate();
        language.SelectionChanged+=(_,_)=>Translate();
        browse.Click+=(_,_)=>{var pick=new OpenFolderDialog();if(pick.ShowDialog(window)==true)folder.Text=pick.FolderName;};
        bool running=false;
        window.Closing+=(_,e)=>e.Cancel=running;
        apply.Click+=async (_,_)=>{
            var password=first.Password;
            if(folder.Text==""||password.Trim().Length<12||password!=again.Password)
            {
                feedback.Text=L("Choose a folder and enter the same password twice.","ෆෝල්ඩරයක් තෝරා එකම මුරපදය දෙවරක් ඇතුළත් කරන්න.");
                return;
            }
            var directory=folder.Text;
            first.Clear();again.Clear();
            running=true;body.IsEnabled=false;
            feedback.Text=L("Verifying and encrypting…","සත්‍යාපනය හා සංකේතනය සිදු වෙමින් පවතී…");
            try
            {
                if(!ticket.EnsureCurrent()){running=false;window.DialogResult=false;return;}
                var archive=await Task.Run(()=>DatabaseProtection.Migrate(path,directory,password));
                MessageBox.Show(window,L("Verified backup saved","සත්‍යාපිත උපස්ථය සුරකින ලදී")+"\n"+archive,"MoneyFlow");
                running=false;
                window.DialogResult=true;
            }
            catch(Exception ex){feedback.Text=ex.Message;}
            finally{running=false;body.IsEnabled=true;}
        };
        return window.ShowDialog()==true;
    }
}
