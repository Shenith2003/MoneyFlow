using Microsoft.Data.Sqlite;
using MoneyFlow.Domain;
using static MoneyFlow.Domain.Rules;

namespace MoneyFlow.Infrastructure;

public enum AccountDeletionBlock { None, Changed, Managed, History, Plan, Library }

public sealed partial class Ledger
{
    // The preview is only for the dialog. Recheck every dependency under the
    // same immediate transaction that removes the account and its opening.
    public AccountDeletionBlock CheckAccountDeletion(Account expected) => Read(db =>
    {
        using var tx = db.BeginTransaction(deferred: true);
        return CheckAccountDeletion(db, tx, expected);
    });

    static AccountDeletionBlock CheckAccountDeletion(SqliteConnection db, SqliteTransaction tx, Account expected)
    {
        long id = expected.Id;
        var current = FindAccount(db, tx, id);
        if (current.Kind == AccountKind.InTransit || current.Closed) return AccountDeletionBlock.Managed;
        if (current != (expected with { Balance = 0, Verified = null, VerifiedAt = null }))
            return AccountDeletionBlock.Changed;
        // Examine every date and every funding line, including zero-net and
        // reversed activity. Loan interest can live on a cash account alone.
        if (Scalar(db, tx, """
            SELECT 1 FROM LedgerTransactions WHERE (AccountId=@p0 OR OtherId=@p0) AND Kind<>'Opening'
            UNION ALL SELECT 1 FROM LedgerEntries e JOIN LedgerTransactions t ON t.Id=e.TransactionId
                WHERE e.AccountId=@p0 AND t.Kind<>'Opening'
            UNION ALL SELECT 1 FROM CashCounts WHERE AccountId=@p0
            UNION ALL SELECT 1 FROM AllocationChanges WHERE AccountId=@p0
            UNION ALL SELECT 1 FROM JournalReceipts r JOIN LedgerTransactions t ON t.Id=r.JournalId
                WHERE t.AccountId=@p0
            UNION ALL SELECT 1 FROM AuditLogs a JOIN LedgerTransactions t ON t.Plan=a.Entity
                WHERE a.EntityId=@p0 AND a.Action='Unlink' AND a.Entity GLOB 'Loan/[0-9]*'
            LIMIT 1
            """, id) != 0) return AccountDeletionBlock.History;
        if (Scalar(db, tx, "SELECT SUM(Amount) FROM LedgerEntries WHERE AccountId=@p0", id) != expected.Balance)
            return AccountDeletionBlock.Changed;
        if (Scalar(db, tx, "SELECT 1 FROM PlanAccounts WHERE AccountId=@p0 LIMIT 1", id) != 0)
            return AccountDeletionBlock.Plan;
        long opening = Scalar(db, tx, "SELECT Id FROM LedgerTransactions WHERE AccountId=@p0 AND Kind='Opening'", id);
        if (ReadLibrary(db, tx).Any(e => e.Data.AccountId == id || e.Data.OtherId == id ||
                e.Data.Payments?.Any(p => p.AccountId == id) == true || opening != 0 && e.Data.OriginalId == opening))
            return AccountDeletionBlock.Library;
        return AccountDeletionBlock.None;
    }

    public void DeleteAccount(Account expected) => Write((db, tx) =>
    {
        Require(CheckAccountDeletion(db, tx, expected) == AccountDeletionBlock.None,
            "The account has changed or is in use. Refresh before deleting.");
        long id = expected.Id;
        if (expected.Balance != 0) DeleteAccountOpening(db, tx, id);
        Run(db, tx, """
            DELETE FROM UserSettings WHERE Key='wallet' AND Value=CAST(@p0 AS TEXT);
            DELETE FROM DebtContacts WHERE AccountId=@p0;
            DELETE FROM SavingsContainers WHERE AccountId=@p0;
            DELETE FROM Accounts WHERE Id=@p0;
            """, id);
        Audit(db, tx, "Delete", "Account", id);
        return true;
    });

    static List<long> ContactDebts(SqliteConnection db, SqliteTransaction? tx, long id) =>
        Query(db, tx, "SELECT AccountId FROM DebtContacts WHERE ContactId=@p0 ORDER BY AccountId", r => r.GetInt64(0), id);

    public IReadOnlyList<long> ContactDebts(long contactId) => Read(db => ContactDebts(db, null, contactId));

    static bool IsCurrentContact(SqliteConnection db, SqliteTransaction tx, Contact c) =>
        Scalar(db, tx, """
            SELECT 1 FROM Contacts WHERE Id=@p0 AND ProfileId=@p1 AND Name COLLATE BINARY=@p2 AND Role=@p3 AND Details=@p4
            """, c.Id, c.ProfileId, c.Name, c.Role, c.Details) == 1;

    public void DeleteContact(Contact expected, Contact? replacement = null, IReadOnlyList<long>? reviewedDebts = null)
        => Write((db, tx) =>
    {
        var links = ContactDebts(db, tx, expected.Id);
        Require(IsCurrentContact(db, tx, expected) && links.SequenceEqual(reviewedDebts ?? []),
            "Contact details or linked accounts changed. Refresh and review them again.");
        if (links.Count != 0)
        {
            Require(replacement != null && replacement.Id != expected.Id && replacement.ProfileId == expected.ProfileId
                && IsCurrentContact(db, tx, replacement), "Choose another contact from this profile.");
            foreach (long account in links) LinkDebt(db, tx, account, replacement!.Id, null);
        }
        Run(db, tx, "DELETE FROM Contacts WHERE Id=@p0", expected.Id);
        Audit(db, tx, "Delete", "Contact", expected.Id);
        return true;
    });
}
