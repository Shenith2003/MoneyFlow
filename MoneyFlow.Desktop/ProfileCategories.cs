using System.Windows;
using System.Windows.Controls;
using MoneyFlow.Domain;
using MoneyFlow.Infrastructure;

namespace MoneyFlow.Desktop;

public partial class MainWindow
{
    void ManageCategories(long profileId)
    {
        var profile=Db.Profiles().Single(x=>x.Id==profileId);
        var fields=new List<(TextBox Parent,TextBox Child)>();
        var rows=Stack();
        void Insert(string parent="",string child="")
        {
            var p=Box(parent);var c=Box(child);
            fields.Add((p,c));
            Grid? row=null;
            row=Columns([1,1,0],p,c,Btn(Tr("Remove","ඉවත් කරන්න"),()=>{
                fields.Remove((p,c));rows.Children.Remove(row!);
            }));
            Append(rows,[row],6,0);
        }
        foreach(var path in Db.Categories(profileId))Insert(path.Parent,path.Child);
        if(fields.Count==0)Insert();
        Dialog(profile.Name+" · "+Tr("Subcategories","උපකාණ්ඩ"),Stack(
            Txt(Tr("These choices appear when entering transactions. Changing them leaves past entries unchanged.",
                "ගනුදෙනු ඇතුළත් කිරීමේදී මේවා තෝරා ගත හැක. පැරණි ගනුදෙනු වෙනස් නොවේ."),13,Muted),
            Pair(Heading(Tr("Category","කාණ්ඩය")),Heading(Tr("Subcategory","උපකාණ්ඩය"))),rows,
            Row(Btn(Tr("Add row","පේළියක් එක් කරන්න"),()=>Insert()))),
            ()=>Db.SaveCategories(profileId,fields.Where(f=>!string.IsNullOrWhiteSpace(f.Parent.Text+f.Child.Text))
                .Select(f=>new MoneyFlow.Infrastructure.CategoryPath(profileId,f.Parent.Text,f.Child.Text))),width:610);
    }
    Func<string> BindCategory(ComboBox account,ComboBox category,ComboBox child,string initial)
    {
        var parts=initial.Split(" / ",2,StringSplitOptions.TrimEntries);
        category.IsEditable=child.IsEditable=true;
        var paths=new List<MoneyFlow.Infrastructure.CategoryPath>();
        void LoadChildren(string parent)
        {
            var current=child.Text;
            child.ItemsSource=paths.Where(x=>x.Parent.Equals(parent.Trim(),StringComparison.OrdinalIgnoreCase)&&x.Child.Length>0)
                .Select(x=>x.Child).ToList();
            child.SelectedIndex=-1;
            child.Text=current;
        }
        void LoadProfile()
        {
            if(account.SelectedItem is not Account selected)return;
            var parent=category.Text;
            paths=Db.Categories(selected.ProfileId);
            category.ItemsSource=Db.Get("categories."+selected.ProfileId,Db.Get("categories",DefaultCategories))
                .Split(',',StringSplitOptions.TrimEntries|StringSplitOptions.RemoveEmptyEntries)
                .Concat(paths.Select(p=>p.Parent)).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            category.SelectedIndex=-1;
            category.Text=parent;
            LoadChildren(parent);
        }
        LoadProfile();category.Text=parts[0];LoadChildren(parts[0]);child.Text=parts.ElementAtOrDefault(1)??"";
        account.SelectionChanged+=(_,_)=>Safe(()=>{category.Text="";child.Text="";LoadProfile();});
        category.SelectionChanged+=(_,_)=>{if(category.SelectedItem is string value){child.Text="";LoadChildren(value);}};
        child.DropDownOpened+=(_,_)=>LoadChildren(category.Text);
        return ()=>{
            var parent=category.Text.Trim();var sub=child.Text.Trim();
            if(sub.Length==0)return parent;
            if(parent.Length==0||sub.Contains('/')||parent.Contains('/'))
                throw new ArgumentException(Tr("Enter one parent category and one subcategory.","ප්‍රධාන කාණ්ඩයක් සහ උපකාණ්ඩයක් ඇතුළත් කරන්න."));
            return parent+" / "+sub;
        };
    }
}
