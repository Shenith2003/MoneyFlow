using System.Windows.Controls;
using MoneyFlow.Domain;
using MoneyFlow.Infrastructure;

namespace MoneyFlow.Desktop;

public partial class MainWindow
{
    string FrequencyName(Cycle cycle) => cycle switch
    {
        Cycle.Once=>Tr("Once","එක් වරක්"), Cycle.Daily=>Tr("Daily","දිනපතා"),
        Cycle.Weekly=>Tr("Weekly","සතිපතා"), Cycle.Monthly=>Tr("Monthly","මාසික"),
        Cycle.Quarterly=>Tr("Quarterly","තුන් මසකට වරක්"), Cycle.Yearly=>Tr("Yearly","වාර්ෂික"),
        Cycle.CustomDays=>Tr("Custom interval","අභිමත කාල පරතරය"), Cycle.Weeks52=>Tr("52 weeks","සති 52"),
        _=>Friendly(cycle)
    };
    ComboBox FrequencyPicker(Cycle[] allowed, Cycle chosen=Cycle.Once) =>
        Pick(allowed.Select(FrequencyName).ToArray(),FrequencyName(chosen));

    string PlanTypeName(PlanType type) => Tr(Friendly(type),type switch
    {
        PlanType.Bill=>"බිල්පත", PlanType.Subscription=>"දායකත්වය", PlanType.Loan=>"ණය",
        PlanType.Budget=>"අයවැය",PlanType.Challenge=>"ඉතුරුම් අභියෝගය",PlanType.Goal=>"ඉතුරුම් ඉලක්කය",
        _=>Friendly(type)
    });
    string PlanState(string label) => Tr(label,label switch
    {
        "Paid"=>"ගෙවා ඇත", "Credit"=>"වැඩිපුර ගෙවා ඇත", "Cancelled"=>"අවලංගුයි", "Overdue"=>"කල් ඉකුත්",
        "Partially paid"=>"කොටසක් ගෙවා ඇත", "Partially paid · overdue"=>"කොටසක් ගෙවා ඇත · කල් ඉකුත්",
        "Upcoming"=>"ඉදිරියට", "Reversed"=>"ආපසු හරවා ඇත", "Met"=>"සපුරා ඇත",
        "Missed"=>"මඟ හැරුණු", "Open"=>"විවෘත", "Verified"=>"තහවුරු කළ", "Estimate"=>"ඇස්තමේන්තුව",
        "Borrow money"=>"ණයක් ගැනීම", "Lend money"=>"ණයක් දීම", "Pay on behalf of someone"=>"වෙනුවෙන් ගෙවීම",
        "Receive on behalf of someone"=>"වෙනුවෙන් ලැබීම", "Existing loan owed"=>"ගෙවිය යුතු පවතින ණය",
        "Existing receivable"=>"ලැබිය යුතු මුදල්", "Existing supplier payable"=>"සැපයුම්කරුට ගෙවිය යුතු මුදල්",
        _=>label
    });
    string PlanAccountKind(AccountKind kind) => Tr(Friendly(kind),kind switch
    {
        AccountKind.Wallet=>"පසුම්බිය", AccountKind.HomeCash=>"නිවසේ මුදල්", AccountKind.Current=>"ජංගම ගිණුම",
        AccountKind.Savings=>"ඉතුරුම් ගිණුම", AccountKind.FixedDeposit=>"ස්ථාවර තැන්පතුව", AccountKind.PiggyBank=>"කැටය",
        AccountKind.CoinJar=>"කාසි බඳුන", AccountKind.MoneyBox=>"මුදල් පෙට්ටිය", AccountKind.Envelope=>"මුදල් කවරය",
        AccountKind.Emergency=>"හදිසි අරමුදල", AccountKind.Locker=>"සේප්පුව", AccountKind.DailySavings=>"දෛනික ඉතුරුම්",
        AccountKind.CustomContainer=>"ඉතුරුම් බඳුන", AccountKind.Digital=>"ඩිජිටල් පසුම්බිය",
        AccountKind.BusinessCash=>"ව්‍යාපාරික මුදල්", AccountKind.CreditCard=>"ණය පත",
        AccountKind.Investment=>"ආයෝජනය", AccountKind.ForeignCurrency=>"විදේශ මුදල්",
        AccountKind.InTransit=>"මාරු වෙමින් පවතින මුදල්", AccountKind.Other=>"වෙනත්",
        AccountKind.Receivable=>"ලැබිය යුතු මුදල්", AccountKind.Loan=>"ණය", AccountKind.Payable=>"ගෙවිය යුතු මුදල්",
        AccountKind.Gold=>"රන්", AccountKind.Vehicle=>"වාහනය", AccountKind.Property=>"දේපළ",
        AccountKind.Equipment=>"උපකරණ", AccountKind.OtherAsset=>"වෙනත් වත්කම්",
        AccountKind.OtherLiability=>"වෙනත් වගකීම්", _=>Friendly(kind)
    });
    string PlanActivity(Kind kind) => Tr(Friendly(kind),kind switch
    {
        Kind.Opening=>"ආරම්භක ශේෂය", Kind.Income=>"ආදායම", Kind.Expense=>"වියදම", Kind.Transfer=>"මුදල් මාරුව",
        Kind.BankDeposit=>"බැංකු තැන්පතුව", Kind.AtmWithdrawal=>"ස්වයංක්‍රීය ටෙලර් මුදල් ගැනීම",
        Kind.SavingsDeposit=>"ඉතුරුම් තැන්පතුව", Kind.SavingsWithdrawal=>"ඉතුරුම් ආපසු ගැනීම",
        Kind.LoanGiven=>"දුන් ණය", Kind.LoanReceived=>"ලබාගත් ණය", Kind.PrincipalReceived=>"ලැබුණු මුල් මුදල",
        Kind.PrincipalPaid=>"ගෙවූ මුල් මුදල", Kind.InterestIncome=>"පොලී ආදායම", Kind.InterestExpense=>"පොලී වියදම",
        Kind.Refund=>"මුදල් ආපසු ගෙවීම", Kind.Reimbursement=>"ප්‍රතිපූරණය", Kind.Advance=>"අත්තිකාරම්",
        Kind.ServiceCharge=>"සේවා ගාස්තු", Kind.Adjustment=>"ශේෂ ගැළපීම", Kind.CardPurchase=>"කාඩ්පත් මිලදී ගැනීම",
        Kind.CardSettlement=>"කාඩ්පත් ගෙවීම", Kind.OwnerCapital=>"හිමිකරුගේ ප්‍රාග්ධනය",
        Kind.OwnerWithdrawal=>"හිමිකරුගේ ආපසු ගැනීම්", Kind.Split=>"බෙදුණු ගෙවීම", Kind.Pending=>"පොරොත්තු මාරුව",
        Kind.Completion=>"සම්පූර්ණ කළ මාරුව", Kind.Reversal=>"ආපසු හැරවීම", Kind.Exchange=>"මුදල් හුවමාරුව",
        Kind.Valuation=>"තක්සේරුව", _=>Friendly(kind)
    });
}
