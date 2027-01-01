using System.Collections;
using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Input;
using System.Windows.Controls.Primitives;
using MoneyFlow.Application;
using MoneyFlow.Domain;

namespace MoneyFlow.Desktop;

public partial class MainWindow
{
    static Brush Paint(string hex)
    {
        var b = (SolidColorBrush)new BrushConverter().ConvertFromString(hex)!;
        b.Freeze(); return b;
    }
    bool dark;
    Brush Ink => dark ? Paint("#F1F4FA") : Paint("#172536");
    Brush Muted => dark ? Paint("#ACB9CA") : Paint("#607083");
    Brush Accent = Paint("#0C7461");
    Brush Good => dark ? Paint("#69E6BE") : Paint("#087755");
    Brush Bad => dark ? Paint("#FFA49C") : Paint("#BD4336");
    Brush Surface => dark ? Paint("#1C2834") : Brushes.White;
    Brush Line => dark ? Paint("#334355") : Paint("#E2E8ED");
    Brush Ground => dark ? Paint("#111B26") : Paint("#F4F7F9");
    Brush Tint => dark ? Paint("#193F3C") : Paint("#E4F5EF");
    Brush OnAccent => ((SolidColorBrush)Accent).Color is var c && c.R*299+c.G*587+c.B*114 > 148000 ? Paint("#10202A") : Brushes.White;
    bool Private => vm.Private;
    bool Sinhala => vm.Sinhala;
    string Tr(string english, string sinhala) => Sinhala ? sinhala : english;
    string Local(string key) => InterfaceText.Get(key, Sinhala);
    CultureInfo DisplayCulture => Sinhala ? CultureInfo.GetCultureInfo("si-LK") : CultureInfo.InvariantCulture;
    string Money(long minor, string? currency = null) => Private ? "••••••" :
        ((currency ?? Currency) == "LKR" && vm.Rupees ? Tr("Rs.","රු.") : currency ?? Currency) + " " + (minor/100m).ToString("N2", CultureInfo.InvariantCulture);
    long Amount(TextBox input, bool allowZero = false, bool signed = false) => Finance.Parse(input.Text, allowZero, signed);
    string DateLabel(DateTime date) => date.ToString(vm.DateFormat,DisplayCulture);
    string Stamp(DateTime time) => DateLabel(time) + time.ToString(vm.Clock24 ? " HH:mm" : " hh:mm tt", DisplayCulture);
    string Friendly(object value) => System.Text.RegularExpressions.Regex.Replace(value.ToString()!, "(?<=[a-z])(?=[A-Z])"," ");
    TextBlock Txt(string text, double size = 14, Brush? color = null, FontWeight? weight = null) => new()
    {
        Text = text, FontSize = size, Foreground = color ?? Ink, FontWeight = weight ?? FontWeights.Normal,
        TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center
    };
    new TextBlock Icon(string glyph, double size = 17, Brush? color = null)
    {
        var t = Txt(glyph, size, color);
        t.FontFamily = new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets");
        t.HorizontalAlignment = HorizontalAlignment.Center;
        t.TextWrapping = TextWrapping.NoWrap;
        return t;
    }
    Button Btn(string label, Action click, bool primary = false)
    {
        var b = new Button { Content = Local(label), Background = primary ? Accent : Surface, Foreground = primary ? OnAccent : Ink,
            BorderBrush = primary ? Accent : Line, Style = (Style)FindResource("Action"),
            HorizontalContentAlignment = HorizontalAlignment.Center, VerticalContentAlignment = VerticalAlignment.Center, VerticalAlignment=VerticalAlignment.Center };
        b.Click += (_,e) => { e.Handled = true; if (!b.IsEnabled) return; b.IsEnabled = false; try { Safe(click); } finally { b.IsEnabled = true; } };
        return b;
    }
    Button GlyphButton(string glyph,string hint, Action action)
    {
        var b = Btn("",action);
        b.Content = Icon(glyph);
        b.Padding = new Thickness(10);
        b.ToolTip = Local(hint);
        System.Windows.Automation.AutomationProperties.SetName(b,Local(hint));
        return b;
    }
    TextBox Box(string text = "") => new(){ Text = text, MinWidth = 86, MinHeight = 35, VerticalContentAlignment = VerticalAlignment.Center, Padding = new Thickness(10,5,10,5) };
    ComboBox Pick(IEnumerable items, object? selected = null)
    {
        var box = new ComboBox { ItemsSource = items, MinWidth = 92, MinHeight = 35, MaxDropDownHeight = 340, VerticalContentAlignment = VerticalAlignment.Center };
        if (box.Items.Count>0 && box.Items[0] is Account)
        {
            var profiles=Db.Profiles().ToDictionary(p=>p.Id,p=>p.Name);
            var template=new DataTemplate();
            var label=new FrameworkElementFactory(typeof(TextBlock));
            label.SetBinding(TextBlock.TextProperty,new System.Windows.Data.Binding{Converter=new AccountCaption(profiles)});
            label.SetValue(TextBlock.TextTrimmingProperty,TextTrimming.CharacterEllipsis);
            template.VisualTree=label;
            box.ItemTemplate=template;
        }
        if (selected != null) box.SelectedItem = selected;
        if (box.SelectedIndex < 0 && box.Items.Count > 0) box.SelectedIndex = 0;
        return box;
    }
    sealed class AccountCaption(Dictionary<long,string> profiles) : System.Windows.Data.IValueConverter
    {
        public object Convert(object value,Type targetType,object parameter,CultureInfo culture) =>
            value is Account a ? $"{a.Name} · {a.Currency} · {profiles.GetValueOrDefault(a.ProfileId)}" : "";
        public object ConvertBack(object value,Type targetType,object parameter,CultureInfo culture) => System.Windows.Data.Binding.DoNothing;
    }
    // Apply only to built-in, noneditable choices. Canonical values survive a language change.
    ComboBox LocalPick(IEnumerable items, object? selected = null)
    {
        var box=Pick(items,selected);
        if (!Sinhala) return box;
        var label=new FrameworkElementFactory(typeof(TextBlock));
        label.SetBinding(TextBlock.TextProperty,new System.Windows.Data.Binding{Converter=new OptionCaption()});
        label.SetValue(TextBlock.TextTrimmingProperty,TextTrimming.CharacterEllipsis);
        box.ItemTemplate=new DataTemplate{VisualTree=label};
        return box;
    }
    sealed class OptionCaption : System.Windows.Data.IValueConverter
    {
        public object Convert(object value,Type targetType,object parameter,CultureInfo culture) =>
            InterfaceText.Get(value?.ToString() ?? "",true);
        public object ConvertBack(object value,Type targetType,object parameter,CultureInfo culture) => System.Windows.Data.Binding.DoNothing;
    }
    DatePicker Day(DateTime? value = null)
    {
        var picker=new DatePicker { SelectedDate = value ?? DateTime.Today, MinWidth = 145, MinHeight = 35 };
        if(Sinhala)picker.Language=System.Windows.Markup.XmlLanguage.GetLanguage("si-LK");
        return picker;
    }
    CheckBox Check(string label, bool value) => new(){ Content = Local(label), Tag=label, IsChecked = value, Foreground = Ink, VerticalAlignment = VerticalAlignment.Center };
    FrameworkElement Field(string label, FrameworkElement control)
    {
        label=Local(label);
        var f = Stack(Txt(label, 12.5, Muted, FontWeights.SemiBold), control);
        ((FrameworkElement)f.Children[0]).Margin = new Thickness(0,0,0,5);
        System.Windows.Automation.AutomationProperties.SetName(control, label);
        return f;
    }
    T SizeTo<T>(T c, double width) where T:FrameworkElement { c.Width=width; return c; }
    static void Append(Panel container, IEnumerable<UIElement> elements, double v, double h)
    {
        foreach (var child in elements)
        {
            if (container.Children.Count > 0 && container.Children[^1] is FrameworkElement prev)
                prev.Margin = new Thickness(prev.Margin.Left,prev.Margin.Top,prev.Margin.Right+h,prev.Margin.Bottom+v);
            container.Children.Add(child);
        }
    }
    StackPanel Stack(params UIElement[] children) { StackPanel s = new(); Append(s,children,12,0); return s; }
    WrapPanel Row(params UIElement[] children)
    {
        var row = new WrapPanel { VerticalAlignment = VerticalAlignment.Center };
        Append(row,children,0,8); return row;
    }
    Grid Columns(double[] weights, params UIElement[] children)
    {
        var g = new Grid();
        for(int i=0;i<children.Length;i++)
        {
            if(i>0) g.ColumnDefinitions.Add(new(){Width=new GridLength(14)});
            g.ColumnDefinitions.Add(new(){Width=weights[i]==0 ? GridLength.Auto : new GridLength(weights[i],GridUnitType.Star)});
            Grid.SetColumn(children[i],2*i); g.Children.Add(children[i]);
        }
        return g;
    }
    Grid Pair(UIElement a,UIElement b) => Columns([1,1],a,b);
    Grid Apart(UIElement a,UIElement b) => Columns([1,0],a,b);
    Border Card(UIElement child) => new(){ Background=Surface, BorderBrush=Line, BorderThickness=new Thickness(1),
        CornerRadius=new CornerRadius(14), Padding=new Thickness(19,17,19,17), Child=child };
    Border Pill(string label, Brush? fg = null, Brush? bg = null) => new(){Background=bg ?? Tint, Child=Txt(label,12,fg??Good,FontWeights.SemiBold), Padding=new Thickness(10,4,10,4),CornerRadius=new CornerRadius(18),VerticalAlignment=VerticalAlignment.Center};
    TextBlock Heading(string title) => Txt(title,17,Ink,FontWeights.SemiBold);
    Border RuleLine() => new(){ BorderThickness = new Thickness(0,1,0,0), BorderBrush = Line };
    void Add(params UIElement[] children) => Append(Body,children,16,0);
    void Safe(Action action)
    {
        try { action(); }
        catch (OperationCanceledException) { }
        catch (Exception ex) { if (smoke) throw; Info(ex is OverflowException ? "Amount outside the supported range." : ex.Message); }
    }
    Window Host => OwnedWindows.OfType<Window>().LastOrDefault(w=>w.IsActive) ??
        System.Windows.Application.Current.Windows.OfType<Window>().LastOrDefault(w=>w.IsActive) ?? this;
    void Info(string message) => MessageBox.Show(Host,Local(message),"MoneyFlow",MessageBoxButton.OK,MessageBoxImage.Information);
    bool Confirm(string message) => MessageBox.Show(Host,Local(message),"MoneyFlow",MessageBoxButton.YesNo,MessageBoxImage.Question,MessageBoxResult.No)==MessageBoxResult.Yes;
    void RequireConsent(string message) { if (!Confirm(message)) throw new OperationCanceledException(); }
    bool Dialog(string title, UIElement content, Action? save = null, string submit = "Save", double width = 530,
        (TextBox Input, string Phrase)? confirmation = null)
    {
        var host = Host;
        var w = new Window { Title = "MoneyFlow", Owner=host, WindowStartupLocation=WindowStartupLocation.CenterOwner, ShowInTaskbar=false,
            Background=Surface, Foreground=Ink, Width=Math.Min(width,SystemParameters.WorkArea.Width-20), SizeToContent=SizeToContent.Height, MinWidth=360,
            MaxHeight=Math.Min(SystemParameters.WorkArea.Height-36,960), FontFamily=FontFamily, FontSize=14 };
        var close = Btn(save==null ? Tr("Close","වසන්න") : Tr("Cancel","අවලංගු කරන්න"),()=>w.DialogResult=false);
        close.IsCancel=true;
        var controls = Row(close);
        if (save!=null)
        {
            var ok = Btn(submit=="Save" ? Tr("Save","සුරකින්න") : submit,()=>{save(); w.DialogResult=true;},true);
            if(confirmation is { } check)
            {
                ok.Background=ok.BorderBrush=Paint("#A8332B");
                ok.Foreground=Brushes.White;
                ok.IsEnabled=false;
                check.Input.TextChanged+=(_,_)=>ok.IsEnabled=check.Input.Text==check.Phrase;
            }
            close.Margin = new Thickness(0,0,8,0); controls.Children.Add(ok);
        }
        controls.HorizontalAlignment=HorizontalAlignment.Right;
        controls.Margin=new Thickness(22,16,22,20);
        var header = Txt(title,21,Ink,FontWeights.SemiBold); header.Margin=new Thickness(24,20,24,14);
        var panel = new DockPanel{Background=Surface};
        DockPanel.SetDock(header,Dock.Top); DockPanel.SetDock(controls,Dock.Bottom);
        panel.Children.Add(header); panel.Children.Add(controls);
        panel.Children.Add(new ScrollViewer{VerticalScrollBarVisibility=ScrollBarVisibility.Auto, Padding=new Thickness(24,4,24,8),Content=content});
        w.Content=panel;
        if(smoke && demo) CaptureDialog(w);
        return w.ShowDialog()==true;
    }
    Border Empty(string title,string text, string? action = null, Action? click=null)
    {
        var s=Stack(Heading(Local(title)),Txt(Local(text),14,Muted));
        if(action!=null && click!=null) Append(s,[Row(Btn(action,click,true))],14,0);
        return Card(s);
    }
}
