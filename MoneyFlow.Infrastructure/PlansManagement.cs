using Microsoft.Data.Sqlite;

namespace MoneyFlow.Infrastructure;

public sealed partial class Ledger
{
    internal static Plan RequireCurrentPlan(SqliteConnection db, SqliteTransaction tx, Plan expected)
    {
        var actual = ReadPlans(db, tx, null, expected.Id).SingleOrDefault();
        if (actual == null || actual.Revision != expected.Revision || actual.Type != expected.Type ||
            actual.Active != expected.Active)
            throw new InvalidOperationException("The schedule has changed. Refresh and review it again.");
        return actual;
    }

    internal void EditPlan(Plan p) => Write((db, tx) =>
    {
        var old = RequireCurrentPlan(db, tx, p);
        if (old.Bill || !old.Active) throw new ArgumentException("Choose an active schedule.");
        var s = ValidatePlan(p);
        if (p.Type == PlanType.Loan &&
            (old.Principal != p.Principal || old.ProfileId != p.ProfileId || old.Currency != p.Currency ||
             old.Category != p.Category || !old.AccountIds.SequenceEqual(p.AccountIds) || s.End != null ||
             s.Amount > p.Principal || s.Cycle == Cycle.Once && s.Amount != p.Principal))
            throw new ArgumentException("Keep the original loan, principal and account. Check the installment amount.");
        CheckBudget(db, tx, p, p.Id);
        Run(db, tx, """
            UPDATE Plans SET Name=@p0,ProfileId=@p1,Currency=@p2,Start=@p3,Amount=@p4,Cycle=@p5,
                LastDate=@p6,Interval=@p7,Increase=@p8,Category=@p9,Notes=@p10,Reminder=@p11,
                Carry=@p12,Revision=Revision+1 WHERE Id=@p13
            """, p.Name.Trim(), p.ProfileId, p.Currency, s.Start.Date, s.Amount, s.Cycle, s.End?.Date,
            s.Interval, s.Increase, p.Category.Trim(), p.Notes, p.Reminder, p.Carry, p.Id);
        Run(db, tx, "DELETE FROM PlanAccounts WHERE PlanId=@p0", p.Id);
        LinkPlanAccounts(db, tx, p, p.Id);
        Audit(db, tx, "Edit", "Plan", p.Id);
        return true;
    });

    internal void RestorePlan(Plan plan) => Write((db, tx) =>
    {
        var p = RequireCurrentPlan(db, tx, plan);
        if (p.Active || p.Type == PlanType.Loan) throw new ArgumentException("Choose a stopped schedule.");
        CheckBudget(db, tx, p, p.Id);
        Run(db, tx, "DELETE FROM PlanAccounts WHERE PlanId=@p0", p.Id);
        LinkPlanAccounts(db, tx, p, p.Id);
        Run(db, tx, "UPDATE Plans SET CancelledAt=NULL, Revision=Revision+1 WHERE Id=@p0", p.Id);
        Audit(db, tx, "Restore", "Plan", p.Id);
        return true;
    });

    internal void DeletePlan(Plan plan) => Write((db, tx) =>
    {
        var p = RequireCurrentPlan(db, tx, plan);
        // Interest postings reference a loan through their Plan text only. Keep the
        // account-to-reference mapping in the permanent audit, without names or amounts.
        if (p.Type == PlanType.Loan) Audit(db, tx, "Unlink", $"Loan/{p.Id}", p.AccountIds.Single());
        Run(db, tx, """
            DELETE FROM BillPayments WHERE PlanId=@p0;
            DELETE FROM BillAmounts WHERE PlanId=@p0;
            DELETE FROM PlanAccounts WHERE PlanId=@p0;
            DELETE FROM Plans WHERE Id=@p0;
            """, p.Id);
        Audit(db, tx, "Delete", "Plan", p.Id);
        return true;
    });

    internal string? RetiredLoanReference(long accountId) => Read(db => Query(db, null, """
        SELECT Entity FROM AuditLogs WHERE EntityId=@p0 AND Action='Unlink' AND Entity GLOB 'Loan/[0-9]*'
        """, r => r.GetString(0), accountId).SingleOrDefault());

    internal void UnlinkPayment(Plan plan, long journalId) => Write((db, tx) =>
    {
        var p = RequireCurrentPlan(db, tx, plan);
        if (!p.Bill || Scalar(db, tx, """
            DELETE FROM BillPayments WHERE PlanId=@p0 AND JournalId=@p1 RETURNING JournalId
            """, p.Id, journalId) == 0)
            throw new ArgumentException("Choose a payment linked to this bill.");
        // The recorded invoice price remains independent from how it was paid.
        Run(db, tx, "UPDATE Plans SET Revision=Revision+1 WHERE Id=@p0", p.Id);
        Audit(db, tx, "Unlink", "BillPayment", journalId);
        return true;
    });
}
