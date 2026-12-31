using MoneyFlow.Domain;

namespace MoneyFlow.Application;

public static class Activity
{
    // Within a single account or currency, show the signed movement of those legs.
    // An internal movement with both sides visible has one unsigned principal.
    public static (long Amount,bool Neutral) RegisterValue(this Scope scope,Journal journal)
    {
        var amounts=journal.Entries.Where(e=>e.AccountId!=null && scope.Contains(e)
            && (scope.AccountId==null||scope.AccountId==e.AccountId))
            .GroupBy(e=>e.AccountId).Select(g=>g.Sum(x=>x.Amount)).ToArray();
        if(amounts.Length==0)throw new ArgumentException("No account matches this register.");
        if(amounts.Any(x=>x>0)&&amounts.Any(x=>x<0))
            return (Math.Abs(journal.Data.Amount),true);
        return (amounts.Sum(),journal.Data.Kind==Kind.Opening);
    }

    public static IEnumerable<(DateTime Date,long Amount)> SavingsMovements(
        IEnumerable<Journal> journals,IReadOnlySet<long> selected)
    {
        foreach(var journal in journals)
        {
            if(journal.Reversed||!journal.Data.Kind.IsTransfer())continue;
            // A fee is a separate expense and is always the final account/expense pair.
            var count=journal.Entries.Count-(journal.Data.Fee>0?2:0);
            long net=journal.Entries.Take(count)
                .Where(e=>e.AccountId is long id&&selected.Contains(id)).Sum(e=>e.Amount);
            if(net!=0)yield return (journal.Data.Date,net);
        }
    }
}
