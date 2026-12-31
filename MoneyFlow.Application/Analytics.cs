using MoneyFlow.Domain;

namespace MoneyFlow.Application;

public record MonthPoint(DateTime Start,DateTime End,long Income,long Expenses,long LiquidChange,long NetWorth,long Savings);
public static class Analytics
{
    /// <summary>Calculate month-end balances backwards from closing stocks without adding goals.</summary>
    public static IReadOnlyList<MonthPoint> Months(Summary s, DateTime from, DateTime to)
    {
        if (from>to) throw new ArgumentException("The range starts after its end.");
        var all=s.Accounts.ToDictionary(a=>a.Id);
        bool Saved(Account a)=>a.Physical||a.Kind is AccountKind.Savings or AccountKind.FixedDeposit;
        long net=s.Net,savings=s.Accounts.Where(Saved).Sum(a=>a.Balance);
        var months=s.Journals.ToLookup(j=>(j.Data.Date.Year,j.Data.Date.Month));
        var result=new List<MonthPoint>();
        for(var end=to; ; )
        {
            var start=new DateTime(end.Year,end.Month,1);
            if(start<from)start=from;
            var journals=months[(end.Year,end.Month)];
            long movement=0,savingMovement=0,liquid=0,income=0,expenses=0;
            foreach(var j in journals)
            {
                bool include=false;
                foreach(var e in j.Entries)
                {
                    if(e.AccountId is long id)
                    {
                        include=all.TryGetValue(id,out var account);
                        if(!include)continue;
                        movement+=e.Amount;
                        if(Saved(account!))savingMovement+=e.Amount;
                        if(account!.Liquid)liquid+=e.Amount;
                    }
                    else if(include&&e.Bucket=="Income")income-=e.Amount;
                    else if(include&&e.Bucket=="Expense")expenses+=e.Amount;
                }
            }
            result.Add(new(start,end,income,expenses,liquid,net,savings));
            if(start<=from)break;
            net-=movement;savings-=savingMovement;
            end=start.AddTicks(-1);
        }
        return result;
    }
}
