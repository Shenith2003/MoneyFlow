using System.Text.Json;
using MoneyFlow.Domain;

namespace MoneyFlow.Infrastructure;

public sealed record SavedEntry(string Id,string Frequency,Posting Data,DateTime? Anchor=null,int Index=0)
{
    public IEnumerable<DateTime> Between(DateTime from,DateTime to)
    {
        if(Frequency is not ("Daily" or "Weekly" or "Monthly" or "Yearly") || to<from)yield break;
        var first=Anchor??Data.Date;
        int month=(from.Year-first.Year)*12+from.Month-first.Month;
        int delta=(from.Date-first.Date).Days;
        int i=Math.Max(Index,Frequency switch{"Daily"=>delta,"Weekly"=>delta/7,"Monthly"=>month,_=>month/12});
        int limit=Frequency switch{"Daily"=>(to.Date-first.Date).Days,"Weekly"=>(to.Date-first.Date).Days/7,
            "Monthly"=>(to.Year-first.Year)*12+to.Month-first.Month,_=>to.Year-first.Year};
        for(;i<=limit;i++)
        {
            var date=Frequency switch{"Daily"=>first.AddDays(i),"Weekly"=>first.AddDays(i*7),
                "Monthly"=>first.AddMonths(i),_=>first.AddYears(i)};
            if(date>=from&&date<=to)yield return date;
        }
    }
    public SavedEntry Next()
    {
        var start=Anchor??Data.Date;
        int index=Index+1;
        var date=Frequency switch{
            "Daily"=>start.AddDays(index),
            "Weekly"=>start.AddDays(index*7),
            "Monthly"=>start.AddMonths(index),
            "Yearly"=>start.AddYears(index),
            _=>throw new ArgumentException("Choose a recurrence.")
        };
        return this with{Anchor=start,Index=index,Data=Data with{Date=date}};
    }
}

public sealed partial class Ledger
{
    public List<SavedEntry> Library() => JsonSerializer.Deserialize<List<SavedEntry>>(Get("library","[]"))??[];
    public void SaveLibrary(IEnumerable<SavedEntry> entries) => Set("library",JsonSerializer.Serialize(entries));

    // Advance the next occurrence and post the user-reviewed entry together.
    // An old dialog or a retry cannot consume two schedule occurrences.
    public long PostScheduled(SavedEntry selected,Posting confirmed) => Write((db,tx)=>{
        var json=Query(db,tx,"SELECT Value FROM UserSettings WHERE Key='library'",r=>r.GetString(0)).SingleOrDefault();
        var library=JsonSerializer.Deserialize<List<SavedEntry>>(json??"[]")??[];
        var current=library.SingleOrDefault(x=>x.Id==selected.Id);
        if(current==null||JsonSerializer.Serialize(current)!=JsonSerializer.Serialize(selected))
            throw new InvalidOperationException("The scheduled entry has already changed. Refresh the register.");
        if(confirmed.Date>DateTime.Now)throw new ArgumentException("Wait until this payment has occurred.");
        if(current.Frequency=="Template")throw new ArgumentException("Review templates as new transactions.");
        library.Remove(current);
        if(current.Frequency!="Draft")library.Add(current.Next());
        var key=$"occurrence-{current.Id}-{current.Index}";
        long id=Post(db,tx,confirmed with{Key=key});
        Run(db,tx,"UPDATE UserSettings SET Value=@p0 WHERE Key='library'",JsonSerializer.Serialize(library));
        return id;
    });
}
