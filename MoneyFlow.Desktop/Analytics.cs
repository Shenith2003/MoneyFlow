using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using MoneyFlow.Application;
using MoneyFlow.Domain;

namespace MoneyFlow.Desktop;

public partial class MainWindow
{
    FrameworkElement CompareBars(string title,IReadOnlyList<(string Label,long Value,Action Open)> points)
    {
        var chart=Stack(Heading(Local(title)));
        if (Private||points.Count==0)
        {
            Append(chart,[Txt(Private?"••••••":Tr("No activity in this range.","මෙම කාල සීමාවේ ගනුදෙනු නොමැත."),13,Muted)],10,0);
            return Card(chart);
        }
        var max=points.Max(p=>Math.Abs((decimal)p.Value));
        foreach(var point in points)
        {
            double ratio=max==0?0:(double)(Math.Abs((decimal)point.Value)/max);
            var shape=new Grid{Height=9,VerticalAlignment=VerticalAlignment.Center};
            shape.ColumnDefinitions.Add(new(){Width=new GridLength(ratio,GridUnitType.Star)});
            shape.ColumnDefinitions.Add(new(){Width=new GridLength(1-ratio,GridUnitType.Star)});
            var rail=new Border{Background=Ground,CornerRadius=new CornerRadius(5)};
            Grid.SetColumnSpan(rail,2);shape.Children.Add(rail);
            shape.Children.Add(new Border{Background=point.Value<0?Bad:Good,CornerRadius=new CornerRadius(5)});
            var button=Btn("",point.Open);
            button.HorizontalContentAlignment=HorizontalAlignment.Stretch;
            button.Padding=new Thickness(5);button.BorderBrush=Brushes.Transparent;
            var value=Txt(Money(point.Value),13,point.Value<0?Bad:Ink,FontWeights.SemiBold);value.HorizontalAlignment=HorizontalAlignment.Right;
            button.Content=Columns([1.3,3,1.6],Txt(point.Label,13,Muted),shape,value);
            button.ToolTip=Tr("Open ","විවෘත කරන්න • ")+point.Label;
            button.MouseEnter+=(_,_)=>button.Background=Ground;
            button.MouseLeave+=(_,_)=>button.Background=Surface;
            Append(chart,[button],3,0);
        }
        return Card(chart);
    }
    void PeriodBars(Summary s,string name)
    {
        var months=Analytics.Months(s,From,To).Take(12).Reverse().ToList();
        long MetricValue(MonthPoint p)=>name switch{
            "Net worth history"=>p.NetWorth,"Savings growth"=>p.Savings,"Cash flow"=>p.LiquidChange,_=>p.Income-p.Expenses};
        var title=name switch{
            "Net worth history"=>"Closing net worth","Savings growth"=>"Closing savings",
            "Cash flow"=>"Monthly change in liquid accounts",_=>"Monthly income less expenses"};
        Add(CompareBars(title,months.Select(p=>(p.Start.ToString("MMM yyyy",DisplayCulture),MetricValue(p),(Action)(()=>{
            vm.From=p.Start;vm.To=p.End;vm.SetPeriod("Custom range");vm.Page="Transactions";Refresh();
        }))).ToList()));
    }
}
