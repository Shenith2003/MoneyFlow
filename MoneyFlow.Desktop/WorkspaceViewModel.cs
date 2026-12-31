using System.ComponentModel;
using System.Runtime.CompilerServices;
using MoneyFlow.Application;
using MoneyFlow.Domain;

namespace MoneyFlow.Desktop;

public sealed class WorkspaceViewModel(ILedger ledger) : INotifyPropertyChanged
{
    public event PropertyChangedEventHandler? PropertyChanged;
    string page = "Dashboard";
    public string Page { get => page; set { page=value; PropertyChanged?.Invoke(this,new(nameof(Page))); } }
    public long? ProfileId { get; set; }
    public long? AccountId { get; set; }
    public string Currency { get; set; } = "LKR";
    public bool Private { get; set; }
    public bool Sinhala { get; set; }
    public bool Rupees { get; set; }
    public string DateFormat { get; set; } = "dd MMM yyyy";
    public bool Clock24 { get; set; }
    public string Period { get; set; } = "This month";
    public DateTime From { get; set; }
    public DateTime To { get; set; }
    public Scope Scope => new(ProfileId,Currency,AccountId);
    public Summary Summary() => Application.Summary.Calculate(Scope,ledger.Accounts(To), ledger.History(From,To));
    public void SetPeriod(string period)
    {
        Period=period;
        if (period!="Custom range")
            (From,To) = Finance.Period(period,DateTime.Today,
                ledger.Get("week","Monday")=="Monday" ? DayOfWeek.Monday : DayOfWeek.Sunday, int.Parse(ledger.Get("year","1")));
    }
    public void Load()
    {
        Currency = ledger.Get("currency","LKR");
        ProfileId = long.TryParse(ledger.Get("profile"),out var id) && ledger.Profiles().Any(p=>p.Id==id) ? id : null;
        AccountId=null;
        Private = ledger.Get("private")=="1";
        Sinhala = ledger.Get("language")=="සිංහල";
        Rupees = ledger.Get("format","Rs.")=="Rs.";
        DateFormat = ledger.Get("date","dd MMM yyyy");
        Clock24 = ledger.Get("clock","24")=="24";
        SetPeriod("This month");
    }
}
