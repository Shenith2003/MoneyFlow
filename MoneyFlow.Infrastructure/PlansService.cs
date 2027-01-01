using MoneyFlow.Domain;

namespace MoneyFlow.Infrastructure;

public record BillCycle(Plan Plan, DateTime Date, long Paid, long? CycleAmount = null,
    long Discount = 0, long CreditIn = 0)
{
    public long Amount => CycleAmount ?? Plan.Schedule.Amount;
    public long Remaining => checked(Amount - Discount - Paid - CreditIn);
    public long CreditOut => Remaining < 0 ? checked(-Remaining) : 0;
    public string Status(DateTime today, DateTime? through = null)
    {
        var asOf = through is DateTime cutoff && cutoff < today ? cutoff.Date : today.Date;
        bool applied = Paid > 0 || CreditIn > 0 || Discount > 0;
        return Remaining < 0 ? "Credit" : Remaining == 0 ? "Paid" : !Plan.Active ? "Cancelled"
            : Date < asOf ? applied ? "Partially paid · overdue" : "Overdue"
            : applied ? "Partially paid" : "Upcoming";
    }
    public override string ToString() => $"{Plan.Name} · {Date:d} · {Plan.Currency}";
}

public record BudgetStatus(Plan Plan, DateTime Start, DateTime End, long BroughtForward, long Spent)
{
    public long Limit => checked(Plan.Schedule.Amount + BroughtForward);
    public long Remaining => checked(Limit - Spent);
}

public record Contribution(DateTime Date, long Amount, long JournalId, Kind Kind);
public record GoalStatus(Plan Plan, long Balance, long Remaining, DateTime? Forecast,
    IReadOnlyList<Contribution> History);

/// <summary>
/// Plan operations are intentionally separate from posting operations. Only
/// explicit payment, loan and valuation actions may result in new entries.
/// </summary>
public sealed class Planner(Ledger db)
{
    public List<Plan> All(long? profileId = null) => db.ReadPlans(profileId);
    private Plan Find(long id) => All().SingleOrDefault(p => p.Id == id)
        ?? throw new ArgumentException("The plan could not be found.");

    public long Add(Plan plan)
    {
        if (plan.Type == PlanType.Loan) throw new ArgumentException("Record the principal with the loan.");
        return db.Write((c, tx) => Ledger.InsertPlan(c, tx, Normalize(plan)));
    }

    static Plan Normalize(Plan plan)
    {
        if (plan.Type != PlanType.Budget) return plan;
        var start = plan.Schedule.Start;
        return plan with { Schedule = plan.Schedule with { Start = new(start.Year, start.Month, 1) } };
    }

    public void Cancel(long id) => db.StopPlan(id);
    public void Cancel(Plan plan) => db.StopPlan(plan.Id,plan.Revision);
    public void Restore(Plan plan) => db.RestorePlan(plan);
    public void Delete(Plan plan) => db.DeletePlan(plan);
    public void Edit(Plan plan)
    {
        if (plan.Bill) EditBill(plan);
        else db.EditPlan(Normalize(plan));
    }
    public string? RetiredLoanReference(long accountId) => db.RetiredLoanReference(accountId);
    public void UnlinkPayment(Plan plan, long journalId) => db.UnlinkPayment(plan,journalId);
    public void ChangeDiscount(Plan plan, long journalId, long discount) =>
        db.ChangeDiscount(plan,journalId,discount);
    public void EditBill(Plan updated) => db.EditBill(updated);
    public bool HasBillAmounts(long id) => db.ReadBillPrices(id).Count != 0;
    public void ChangeBillTotal(BillCycle bill, long amount) =>
        db.RecordBill(Find(bill.Plan.Id), bill.Date, null, 0, amount, bill.Plan.Revision, priceOnly:true);
    public long Revalue(Account account, long newValue, bool verified, string reason, string key)
        => db.RevalueAccount(account, newValue, verified, reason, key);
    public List<Payment> Payments(DateTime? through = null) => db.ReadPayments(through);

    public IEnumerable<BillCycle> Cycles(Plan plan, DateTime through, IEnumerable<Payment> payments) =>
        ProjectCycles(plan, through, payments, db.ReadBillPrices(plan.Id));

    // Repricing an installment also changes earlier unpriced dates, even
    // when credit fully paid them. Preview the same allocation as RecordBill
    // without writing prices or opening the database on each keystroke.
    public Func<long, BillCycle> PreviewInstallment(BillCycle bill, IEnumerable<Payment> payments)
    {
        var plan = bill.Plan;
        if (!plan.InstallmentPlan) throw new ArgumentException("Choose an installment plan.");
        var prices = db.ReadBillPrices(plan.Id);
        var posted = payments.Where(x => x.PlanId == plan.Id).ToArray();
        return total =>
        {
            if (total <= 0) throw new ArgumentException("Enter the full amount of this bill.");
            var proposed = new Dictionary<DateTime,long>(prices) { [bill.Date] = total };
            return ProjectCycles(plan, bill.Date, posted, proposed).Last();
        };
    }

    static IEnumerable<BillCycle> ProjectCycles(Plan plan, DateTime through, IEnumerable<Payment> payments,
        IReadOnlyDictionary<DateTime,long> prices)
    {
        if (!plan.Bill) throw new ArgumentException("Choose a bill or subscription.");
        var paid = payments.Where(x => x.PlanId == plan.Id && !x.Reversed)
            .GroupBy(x => x.Due).ToDictionary(x => x.Key, x => (Cash:x.Sum(a => a.Amount), Discount:x.Sum(a => a.Discount)));
        // Each invoice owns its unpaid amount. Only a surplus rolls into the
        // next occurrence, with no new expense, income or second payment.
        long credit = 0;
        foreach (var cycle in BillSchedule.Until(plan, through, prices))
        {
            if (plan.CancelledAt is { } cancel && cycle.Due > cancel.Date && !prices.ContainsKey(cycle.Due)) continue;
            var settled = paid.GetValueOrDefault(cycle.Due);
            var bill = new BillCycle(plan,cycle.Due,settled.Cash,cycle.Amount,settled.Discount,credit);
            credit = bill.CreditOut;
            yield return bill;
        }
    }

    public BillCycle? Unpaid(Plan plan, IEnumerable<Payment> payments) => Unpaid(plan, payments, out _);

    public BillCycle? Unpaid(Plan plan, IEnumerable<Payment> payments, out long closingCredit)
    {
        closingCredit = 0;
        if (!plan.Active) return null;
        foreach (var cycle in Cycles(plan, DateTime.MaxValue, payments))
        {
            if (cycle.Remaining > 0) return cycle;
            closingCredit = cycle.CreditOut;
        }
        return null;
    }

    public long Pay(long id, DateTime due, long accountId, long amount, DateTime date, string key,
        long? billTotal = null, long? expectedRevision = null, long discount = 0)
    {
        if (date.Date>DateTime.Today) throw new ArgumentException("Record payments only after they occur.");
        var p = Find(id);
        var a = db.Accounts().Single(a => a.Id == accountId);
        var kind = a.Kind == AccountKind.CreditCard ? Kind.CardPurchase : Kind.Expense;
        return db.RecordBill(p, due, new(kind, accountId, amount, date,
            Category: p.Category.Length == 0 ? "Bills" : p.Category, Description: p.Name,
            Party: p.Name, Plan: $"Bill/{id}/{due:yyyyMMdd}", Key: key), 0, billTotal, expectedRevision,discount:discount);
    }

    public long Link(long id, DateTime due, long journalId, long? billTotal = null, long? expectedRevision = null,
        long discount = 0) =>
        db.RecordBill(Find(id), due, null, journalId, billTotal, expectedRevision,discount:discount);

    public long StartLoan(Plan loan, DateTime date, AccountKind kind, long? cash, string key,
        long? contactId = null, string? reference = null)
    {
        if (loan.Type != PlanType.Loan || kind is not (AccountKind.Receivable or AccountKind.Loan or AccountKind.Payable)
            || loan.Schedule.Start.Date < date.Date || date.Date > DateTime.Today || loan.Schedule.End != null
            || loan.Schedule.Cycle == Cycle.Once && loan.Schedule.Amount != loan.Principal)
            throw new ArgumentException("Check the loan type, principal, start date and first payment date.");
        bool lending = kind == AccountKind.Receivable;
        return db.Write((c, tx) =>
        {
            if (cash.HasValue) Ledger.CheckPlanCash(c, tx, loan, cash.Value, false);
            var person = Ledger.DebtPerson(c, tx, loan.ProfileId, loan.Name, contactId);
            var label = string.IsNullOrWhiteSpace(reference) ? person.Name : $"{person.Name} · {reference.Trim()}";
            string name = Ledger.DebtLabel(c, tx, loan.ProfileId, label, key);
            long id = db.CreateAccount(c, tx, new(name, kind, loan.ProfileId, loan.Currency,
                Created: date, Notes: loan.Notes), cash.HasValue ? 0 : lending ? loan.Principal : -loan.Principal);
            Ledger.LinkDebt(c, tx, id, person.Id, key);
            long planId = Ledger.InsertPlan(c, tx, loan with { Name = name, AccountIds = [id] });
            if (cash.HasValue)
                db.Post(c, tx, new(lending ? Kind.LoanGiven : Kind.LoanReceived,
                    cash.Value, loan.Principal, date, id, Description: name,
                    Party: person.Name, Plan: $"Loan/{planId}", Key: key));
            return planId;
        });
    }

    public void Repay(long planId, long cash, long principal, long interest, DateTime date, string key)
    {
        if (principal < 0 || interest < 0 || principal == 0 && interest == 0)
            throw new ArgumentException("Enter principal, interest or both.");
        var p = Find(planId);
        if (p.Type != PlanType.Loan) throw new ArgumentException("Choose a loan.");
        var a = db.Accounts().Single(a => a.Id == p.AccountIds.Single());
        if (date < a.Created || date.Date > DateTime.Today)
            throw new ArgumentException("Choose a payment date from the loan start through today.");
        db.Write((c, tx) =>
        {
            Ledger.RequireCurrentPlan(c, tx, p);
            Ledger.CheckPlanCash(c, tx, p, cash, false);
            var party = Ledger.DebtParty(c, tx, a.Id) ?? p.Name;
            if (principal != 0)
                db.Post(c, tx, new(a.Liability ? Kind.PrincipalPaid : Kind.PrincipalReceived,
                    cash, principal, date, a.Id, Description: p.Name, Party: party, Plan: $"Loan/{p.Id}", Key: key));
            if (interest != 0)
                db.Post(c, tx, new(a.Liability ? Kind.InterestExpense : Kind.InterestIncome,
                    cash, interest, date, Category: "Loan interest", Description: p.Name, Party: party,
                    Plan: $"Loan/{p.Id}", Key: key + "-interest"));
            return true;
        });
    }

    public static IEnumerable<Reminder> Installments(Plan p, Account account, DateTime through)
    {
        long remaining = Math.Abs(account.Balance);
        long repaid = Math.Max(0, p.Principal - remaining);
        foreach (var installment in p.Schedule.Until(through))
        {
            if (remaining <= 0) yield break;
            long prepaid = Math.Min(installment.Amount, repaid);
            repaid -= prepaid;
            long due = Math.Min(installment.Amount - prepaid, remaining);
            if (due <= 0) continue;
            yield return new(p, installment.Due, due);
            remaining -= due;
        }
    }

    /// <summary>Next outstanding item per active bill and per unsettled loan.</summary>
    public IReadOnlyList<Reminder> Due(long? profileId, DateTime today)
    {
        var result = new List<Reminder>();
        var plans = All(profileId).Where(p => p.Active && (p.Bill || p.Type == PlanType.Loan)).ToArray();
        if (plans.Length == 0) return result;
        var through = today.Date == DateTime.MaxValue.Date ? DateTime.MaxValue : today.Date.AddDays(1).AddTicks(-1);
        var payments = Payments(through).ToLookup(p => p.PlanId);
        var accounts = db.Accounts(through).ToDictionary(a => a.Id);
        foreach (var p in plans)
        {
            if (p.Bill && Unpaid(p, payments[p.Id]) is { } bill)
                result.Add(new(p, bill.Date, bill.Remaining));
            if (p.Type == PlanType.Loan && accounts.TryGetValue(p.AccountIds[0], out var loan)
                && Installments(p, loan, DateTime.MaxValue).FirstOrDefault() is { } item)
                result.Add(item);
        }
        return result.OrderBy(i => i.Date).ToArray();
    }

    public static BudgetStatus Budget(Plan p, DateTime through, IEnumerable<Journal> history)
    {
        if (p.Type != PlanType.Budget) throw new ArgumentException("Choose a budget.");
        var first = p.Schedule.Start.Date;
        int months = p.Schedule.Cycle == Cycle.Yearly ? 12 : 1;
        int Index(DateTime d) => ((d.Year - first.Year) * 12 + d.Month - first.Month) / months;
        int index = Math.Max(0, Index(through));
        var start = first.AddMonths(index * months);
        var spent = history.Where(j => j.Data.Date >= first && j.Data.Date.Date <= through.Date)
            .GroupBy(j => Index(j.Data.Date)).ToDictionary(g => g.Key, g => g.SelectMany(j => j.Entries)
                .Where(e => e.ProfileId == p.ProfileId && e.Currency == p.Currency && e.Bucket == "Expense"
                    && (p.Category.Length == 0 || e.Category.Equals(p.Category, StringComparison.OrdinalIgnoreCase)
                        || e.Category.StartsWith(p.Category+" / ", StringComparison.OrdinalIgnoreCase)))
                .Sum(e => e.Amount));
        long carry = 0;
        if (p.Carry)
            for (int i = 0; i < index; i++)
                carry = Math.Max(0, checked(carry + p.Schedule.Amount - spent.GetValueOrDefault(i)));
        return new(p, start, start.AddMonths(months).AddDays(-1), carry, spent.GetValueOrDefault(index));
    }

    // Transfers between two accounts in the same goal net to zero. Balance
    // corrections and valuations change progress but are not contributions.
    public static List<Contribution> Contributions(Plan p, IEnumerable<Journal> history, DateTime through)
    {
        var ids = p.AccountIds.ToHashSet();
        return history.Where(j => j.Data.Date >= p.Schedule.Start.Date && j.Data.Date.Date <= through.Date
                && j.Data.Kind is not (Kind.Opening or Kind.Valuation or Kind.Adjustment or Kind.Reversal)
                && !j.Reversed)
            .Select(j => new Contribution(j.Data.Date, j.Entries.Where(e => e.AccountId is long id && ids.Contains(id))
                .Sum(e => e.Amount), j.Id, j.Data.Kind))
            .Where(c => c.Amount != 0).OrderByDescending(c => c.Date).ToList();
    }

    public static GoalStatus Goal(Plan p, IReadOnlyList<Account> accounts, IEnumerable<Journal> history, DateTime through)
    {
        long balance = accounts.Where(a => p.AccountIds.Contains(a.Id)).Sum(a => a.Balance);
        long left = Math.Max(0, checked(p.Schedule.Amount - balance));
        var contributions = Contributions(p, history, through);
        var average = (decimal)contributions.Sum(c => c.Amount) / Math.Max(1, (through.Date - p.Schedule.Start.Date).Days + 1);
        return new(p, balance, left, SavingsProgress.Estimate(through.Date, average, left), contributions);
    }

    public static SavingsProgress Challenge(Plan p, Account a, IEnumerable<Journal> history, DateTime through) =>
        SavingsProgress.Calculate(p.Schedule, through,
            Contributions(p, history, through).Where(c => c.Amount > 0).Select(c => (c.Date, c.Amount)),
            a.Target > 0 ? Math.Max(0, a.Target - a.Balance) : null);

    public SavingsProgress Progress(Plan p,Account a,DateTime through) =>
        SavingsProgress.Calculate(p.Schedule,through,
            db.Deposits(a.Id,p.Schedule.Start,through.Date.AddDays(1).AddTicks(-1)),
            a.Target > 0 ? Math.Max(0,a.Target - a.Balance) : null);
}
