using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using MoneyFlow.Application;
using MoneyFlow.Infrastructure;
using Windows.Security.Credentials.UI;

namespace MoneyFlow.Desktop;

/// <summary>Windows desktop apps must use the HWND-bound interop entry point.</summary>
internal sealed class WindowsHello : IWindowsConsent
{
    public static readonly WindowsConsent Broker = new(new WindowsHello());

    public async Task<ConsentStatus> AvailabilityAsync()
    {
        if (!OperatingSystem.IsWindowsVersionAtLeast(10, 0, 22000)) return ConsentStatus.Unavailable;
        return await UserConsentVerifier.CheckAvailabilityAsync() switch
        {
            UserConsentVerifierAvailability.Available => ConsentStatus.Available,
            UserConsentVerifierAvailability.DisabledByPolicy => ConsentStatus.DisabledByPolicy,
            UserConsentVerifierAvailability.DeviceBusy => ConsentStatus.Busy,
            UserConsentVerifierAvailability.NotConfiguredForUser => ConsentStatus.NotConfigured,
            _ => ConsentStatus.Unavailable
        };
    }

    public async Task<ConsentStatus> VerifyAsync(nint owner, string reason)
    {
        if (!OperatingSystem.IsWindowsVersionAtLeast(10, 0, 22000) || owner == 0)
            return ConsentStatus.Unavailable;
        return await UserConsentVerifierInterop.RequestVerificationForWindowAsync(owner, reason) switch
        {
            UserConsentVerificationResult.Verified => ConsentStatus.Verified,
            UserConsentVerificationResult.Canceled => ConsentStatus.Cancelled,
            UserConsentVerificationResult.DeviceBusy => ConsentStatus.Busy,
            _ => ConsentStatus.Denied
        };
    }

    public static string Explain(ConsentStatus status, bool sinhala) => status switch
    {
        ConsentStatus.NotConfigured => sinhala ? "Windows සැකසුම් තුළ Windows Hello සකසන්න." : "Set up Windows Hello in Windows sign-in options.",
        ConsentStatus.DisabledByPolicy => sinhala ? "Windows ප්‍රතිපත්තිය අනුව මෙම විකල්පය අක්‍රියයි." : "Windows policy has disabled this option.",
        ConsentStatus.Busy => sinhala ? "Windows Hello කාර්යබහුලයි. නැවත උත්සාහ කරන්න." : "Windows Hello is busy. Try again.",
        ConsentStatus.Cancelled => sinhala ? "තහවුරු කිරීම අවලංගු විය." : "Verification cancelled.",
        ConsentStatus.Verified => sinhala ? "Windows Hello තහවුරු කළා." : "Windows Hello verified.",
        ConsentStatus.Available => sinhala ? "Windows Hello භාවිත කළ හැක." : "Windows Hello is available.",
        ConsentStatus.Denied => sinhala ? "Windows Hello මගින් තහවුරු කළ නොහැකි විය." : "Windows Hello could not verify you.",
        _ => sinhala ? "මෙම උපාංගයේ Windows Hello භාවිත කළ නොහැක." : "Windows Hello is unavailable on this device."
    };
}

/// <summary>This dialog works before a ledger or MainWindow is constructed.</summary>
internal sealed class UnlockPrompt : Window
{
    private readonly PasswordBox password = new() { MinHeight=40, Padding=new Thickness(8), MaxLength=512 };
    private readonly TextBlock error = new() { TextWrapping=TextWrapping.Wrap, Margin=new Thickness(0,8,0,10) };
    private readonly Button unlock, hello;
    private readonly bool sinhala, allowHello;
    private readonly byte[] verifier;
    private int attempts;
    private bool pending;
    private string T(string en, string si) => sinhala ? si : en;

    public UnlockPrompt(byte[] verifier, bool allowHello, bool sinhala)
    {
        this.verifier=verifier;
        this.allowHello=allowHello;
        this.sinhala=sinhala;
        Title="MoneyFlow";
        Width=430;
        ResizeMode=ResizeMode.NoResize;
        WindowStartupLocation=WindowStartupLocation.CenterScreen;
        SizeToContent=SizeToContent.Height;
        FontFamily=new FontFamily("Segoe UI Variable Text, Segoe UI, Nirmala UI");
        FontSize=14;
        var heading=new TextBlock { Text="MoneyFlow", FontSize=25, FontWeight=FontWeights.SemiBold, Margin=new Thickness(0,0,0,18) };
        string label=T("App password or PIN", "යෙදුමේ මුරපදය හෝ PIN අංකය");
        AutomationProperties.SetName(password,label);
        AutomationProperties.SetLiveSetting(error,AutomationLiveSetting.Polite);
        var panel=new StackPanel { Margin=new Thickness(26) };
        panel.Children.Add(heading);
        panel.Children.Add(new TextBlock { Text=label, Margin=new Thickness(0,0,0,7) });
        panel.Children.Add(password);
        panel.Children.Add(error);
        unlock=new Button
        {
            Content=T("Unlock","විවෘත කරන්න"), IsDefault=true, Background=Brushes.Teal, Foreground=Brushes.White,
            HorizontalAlignment=HorizontalAlignment.Stretch, HorizontalContentAlignment=HorizontalAlignment.Center,
            Style=(Style)FindResource("Action")
        };
        unlock.Click+=PasswordClick;
        panel.Children.Add(unlock);
        hello=new Button { Content=T("Use Windows Hello","Windows Hello භාවිත කරන්න"),
            HorizontalAlignment=HorizontalAlignment.Stretch, Margin=new Thickness(0,8,0,0) };
        hello.Click+=HelloClick;
        if(allowHello) panel.Children.Add(hello);
        var exit=new Button { IsCancel=true, Content=T("Exit","පිටවන්න"), HorizontalAlignment=HorizontalAlignment.Stretch, Margin=new Thickness(0,8,0,0) };
        panel.Children.Add(exit);
        Content=panel;
        Loaded+=(_,_)=>password.Focus();
        Closed+=(_,_)=>password.Clear();
    }

    private void Waiting(bool wait)
    {
        pending=wait;
        unlock.IsEnabled=hello.IsEnabled=password.IsEnabled=!wait;
        if (!wait) password.Focus();
    }

    private async void PasswordClick(object sender, RoutedEventArgs e)
    {
        if(pending) return;
        Waiting(true);
        string candidate=password.Password;
        password.Clear();
        try
        {
            var accepted=await Task.Run(()=>AppCredential.Verify(candidate,verifier));
            if (!IsVisible) return;
            if (accepted) { DialogResult=true; return; }
            int seconds=Math.Min(30,1<<Math.Min(5,attempts++));
            error.Text=T($"Incorrect password or PIN. Try again in {seconds} s.",
                $"මුරපදය හෝ PIN අංකය වැරදියි. තත්පර {seconds} කින් නැවත උත්සාහ කරන්න.");
            await Task.Delay(seconds*1000);
            error.Text="";
        }
        catch(Exception)
        {
            error.Text=T("Verification failed. Keep the data folder intact. See the backup guide for recovery.",
                "තහවුරු කිරීම අසාර්ථකයි. දත්ත ගොනු ආරක්ෂා කර උපස්ථ මාර්ගෝපදේශය බලන්න.");
        }
        finally { if(IsVisible) Waiting(false); }
    }

    private async void HelloClick(object sender, RoutedEventArgs e)
    {
        if(pending || !allowHello) return;
        Waiting(true);
        password.Clear();
        try
        {
            var result=await WindowsHello.Broker.RequestAsync(allowHello,new WindowInteropHelper(this).Handle,
                T("Unlock MoneyFlow","MoneyFlow විවෘත කරන්න"));
            if(!IsVisible) return;
            if(result==ConsentStatus.Verified) { DialogResult=true; return; }
            error.Text=WindowsHello.Explain(result,sinhala)+" "+T("You can enter your app password or PIN.",
                "යෙදුමේ මුරපදය හෝ PIN අංකය භාවිත කළ හැක.");
        }
        finally { if(IsVisible) Waiting(false); }
    }
}
