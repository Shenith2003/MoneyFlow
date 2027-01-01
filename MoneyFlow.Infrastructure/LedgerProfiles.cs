using Microsoft.Data.Sqlite;
using MoneyFlow.Domain;
using System.Text.Json;
using static MoneyFlow.Domain.Rules;

namespace MoneyFlow.Infrastructure;

// Counts include archived records, every date and every currency, regardless of UI filters.
public sealed record RemovalReview(Profile? Profile, long Profiles, long Accounts, long Journals,
    long Plans, long Contacts, long Receipts, int Saved, long Revision);

public sealed partial class Ledger
{
    // SQLite can reuse the highest rowid after a delete. A prior journal reference
    // or audit event must never be attributed to a new object in this workspace.
    internal static long NextEntityId(SqliteConnection db, SqliteTransaction tx, string entity)
    {
        long live = entity switch
        {
            "Profile" => Scalar(db,tx,"SELECT max(Id) FROM Profiles"),
            "Account" => Scalar(db,tx,"SELECT max(Id) FROM Accounts"),
            "Contact" => Scalar(db,tx,"SELECT max(Id) FROM Contacts"),
            "Plan" => Scalar(db,tx,"SELECT max(Id) FROM Plans"),
            "Journal" => Scalar(db,tx,"SELECT max(Id) FROM LedgerTransactions"),
            "Receipt" => Scalar(db,tx,"SELECT max(Id) FROM ReceiptFiles"),
            "CashCount" => Scalar(db,tx,"SELECT max(Id) FROM CashCounts"),
            "AllocationChanges" => Scalar(db,tx,"SELECT max(Id) FROM AllocationChanges"),
            _ => throw new ArgumentOutOfRangeException(nameof(entity))
        };
        return checked(1+Math.Max(live,Scalar(db,tx,"SELECT max(EntityId) FROM AuditLogs WHERE Entity=@p0",entity)));
    }

    public void UpdateProfile(Profile original, string name, bool business) => Write((db,tx) =>
    {
        Require(!string.IsNullOrWhiteSpace(name),"Enter a profile name.");
        Require(Scalar(db,tx,"SELECT 1 FROM Profiles WHERE Name=@p0 AND Id<>@p1",name.Trim(),original.Id)==0,
            "This profile name is already in use.");
        Require(Scalar(db,tx,"""
            UPDATE Profiles SET Name=@p0,Business=@p1
            WHERE Id=@p2 AND Name COLLATE BINARY=@p3 AND Business=@p4 RETURNING Id
            """,name.Trim(),business,original.Id,original.Name,original.Business)==original.Id && original.Id>0,
            "This profile has changed. Refresh and try again.");
        Audit(db,tx,"Edit","Profile",original.Id);
        return true;
    });

    public RemovalReview ReviewProfileDeletion(Profile profile) =>
        ReviewRemoval(profile ?? throw new ArgumentNullException(nameof(profile)));
    public RemovalReview ReviewWorkspaceReset() => ReviewRemoval(null);

    RemovalReview ReviewRemoval(Profile? profile) => Read(db =>
    {
        using var tx=db.BeginTransaction(deferred:true);
        return ScopeRemoval(db,tx,profile,out _);
    });

    static RemovalReview ScopeRemoval(SqliteConnection db, SqliteTransaction tx, Profile? profile, out List<SavedEntry> kept)
    {
        var id=profile?.Id;
        if(profile!=null)
            Require(Scalar(db,tx,"SELECT 1 FROM Profiles WHERE Id=@p0 AND Name COLLATE BINARY=@p1 AND Business=@p2",
                id,profile.Name,profile.Business)==1,"This profile has changed. Refresh and try again.");

        // Connection-local sets are built again under the write lock before removing any rows.
        Run(db,tx,"""
            CREATE TEMP TABLE TargetAccounts(Id INTEGER PRIMARY KEY);
            INSERT INTO TargetAccounts SELECT Id FROM Accounts WHERE @p0 IS NULL OR ProfileId=@p0;
            CREATE TEMP TABLE TargetPlans(Id INTEGER PRIMARY KEY);
            INSERT INTO TargetPlans SELECT Id FROM Plans WHERE @p0 IS NULL OR ProfileId=@p0;
            CREATE TEMP TABLE TargetJournals(Id INTEGER PRIMARY KEY);
            INSERT INTO TargetJournals SELECT Id FROM LedgerTransactions WHERE AccountId IN TargetAccounts;
            CREATE TEMP TABLE TargetCounts(Id INTEGER PRIMARY KEY);
            INSERT INTO TargetCounts SELECT Id FROM CashCounts WHERE AccountId IN TargetAccounts;
            """,id);

        if(profile!=null)
        {
            // Include other-side headers (e.g. an unfinished transfer), split entries,
            // corrected payments and shared reporting history, even for archived accounts.
            Require(Scalar(db,tx,"""
                SELECT EXISTS(
                    SELECT 1 FROM LedgerEntries WHERE (TransactionId IN TargetJournals)<>(ProfileId=@p0)
                    UNION ALL SELECT 1 FROM LedgerTransactions WHERE OtherId IS NOT NULL
                        AND (Id IN TargetJournals)<>(OtherId IN TargetAccounts)
                    UNION ALL SELECT 1 FROM LedgerTransactions WHERE OriginalId IS NOT NULL
                        AND (Id IN TargetJournals)<>(OriginalId IN TargetJournals)
                    UNION ALL SELECT 1 FROM Corrections WHERE (OriginalId IN TargetJournals)<>(ReplacementId IN TargetJournals)
                    UNION ALL SELECT 1 FROM AccountShares s JOIN AllocationChanges c ON c.Id=s.ChangeId
                        WHERE s.ProfileId=@p0 OR c.AccountId IN TargetAccounts
                    UNION ALL SELECT 1 FROM BillPayments WHERE (JournalId IN TargetJournals)<>(PlanId IN TargetPlans)
                    UNION ALL SELECT 1 FROM PlanAccounts WHERE (AccountId IN TargetAccounts)<>(PlanId IN TargetPlans)
                )
                """,id)==0,"This profile has transactions or shared balances with another profile. Deleting it would change their history.");
        }
        var saved=ReadLibrary(db,tx);
        var accounts=Query(db,tx,"SELECT Id FROM TargetAccounts",r=>r.GetInt64(0)).ToHashSet();
        var journals=Query(db,tx,"SELECT Id FROM TargetJournals",r=>r.GetInt64(0)).ToHashSet();
        kept=[];
        if(profile!=null)
            foreach(var item in saved)
            {
                var p=item.Data;
                bool own=accounts.Contains(p.AccountId);
                Require((p.OtherId==null || accounts.Contains(p.OtherId.Value)==own) &&
                        (p.OriginalId==null || journals.Contains(p.OriginalId.Value)==own) &&
                        (p.Payments==null || p.Payments.All(x=>accounts.Contains(x.AccountId)==own)),
                    "Remove or edit saved transactions that link these profiles first.");
                if(!own) kept.Add(item);
            }

        return new(profile,Scalar(db,tx,"SELECT count(*) FROM Profiles WHERE @p0 IS NULL OR Id=@p0",id),
            accounts.Count,journals.Count,Scalar(db,tx,"SELECT count(*) FROM TargetPlans"),
            Scalar(db,tx,"SELECT count(*) FROM Contacts WHERE @p0 IS NULL OR ProfileId=@p0",id),
            Scalar(db,tx,"SELECT count(DISTINCT FileId) FROM JournalReceipts WHERE JournalId IN TargetJournals"),
            saved.Count-kept.Count,Scalar(db,tx,"SELECT max(Id) FROM AuditLogs"));
    }

    public void DeleteProfile(RemovalReview review)
    {
        ArgumentNullException.ThrowIfNull(review.Profile);
        RemoveData(review);
    }

    public void ClearWorkspace(RemovalReview review)
    {
        Require(review.Profile==null,"Review the whole workspace before resetting it.");
        RemoveData(review);
    }

    void RemoveData(RemovalReview review) => Write((db,tx) =>
    {
        var id=review.Profile?.Id;
        Require(ScopeRemoval(db,tx,review.Profile,out var kept)==review,
            "The workspace has changed. Review the records again.");
        BackupVault.Validate(db,tx);
        Run(db,tx,"PRAGMA secure_delete=ON");
        if(id!=null)
        {
            if(review.Saved>0) SaveSetting(db,tx,"library",JsonSerializer.Serialize(kept));
            Run(db,tx,"""
                DELETE FROM UserSettings WHERE Key='categories.'||@p0 OR
                    (Key='profile' AND Value=CAST(@p0 AS TEXT)) OR
                    (Key='wallet' AND CAST(Value AS INTEGER) IN TargetAccounts);
                """,id);
        }
        else Run(db,tx,"DELETE FROM UserSettings");

        Run(db,tx,"""
            DELETE FROM CountTransfers WHERE CountId IN TargetCounts;
            DELETE FROM CashCountItems WHERE CountId IN TargetCounts;
            DELETE FROM CashCounts WHERE Id IN TargetCounts;
            DELETE FROM BillPayments WHERE PlanId IN TargetPlans;
            DELETE FROM BillAmounts WHERE PlanId IN TargetPlans;
            DELETE FROM PlanAccounts WHERE PlanId IN TargetPlans;
            DELETE FROM Plans WHERE Id IN TargetPlans;
            DELETE FROM RemovedJournals WHERE JournalId IN TargetJournals;
            DELETE FROM Corrections WHERE OriginalId IN TargetJournals;
            DELETE FROM ExchangeRates WHERE TransactionId IN TargetJournals;
            DELETE FROM JournalReceipts WHERE JournalId IN TargetJournals;
            INSERT INTO AuditLogs(CreatedUtc,Action,Entity,EntityId)
                SELECT @p0,'Delete','Receipt',Id FROM ReceiptFiles WHERE Id NOT IN (SELECT FileId FROM JournalReceipts);
            DELETE FROM ReceiptFiles WHERE Id NOT IN (SELECT FileId FROM JournalReceipts);
            """,DateTime.UtcNow);
        DeleteScopedJournals(db,tx);
        Run(db,tx,"""
            DELETE FROM AccountShares WHERE ChangeId IN (SELECT Id FROM AllocationChanges WHERE AccountId IN TargetAccounts);
            DELETE FROM AllocationChanges WHERE AccountId IN TargetAccounts;
            DELETE FROM DebtContacts WHERE AccountId IN TargetAccounts;
            DELETE FROM SavingsContainers WHERE AccountId IN TargetAccounts;
            DELETE FROM Accounts WHERE Id IN TargetAccounts;
            INSERT INTO AuditLogs(CreatedUtc,Action,Entity,EntityId)
                SELECT @p1,'Delete','Contact',Id FROM Contacts WHERE @p0 IS NULL OR ProfileId=@p0;
            DELETE FROM Contacts WHERE @p0 IS NULL OR ProfileId=@p0;
            DELETE FROM CategoryPaths WHERE @p0 IS NULL OR ProfileId=@p0;
            DELETE FROM Profiles WHERE @p0 IS NULL OR Id=@p0;
            """,id,DateTime.UtcNow);
        if(id!=null) Audit(db,tx,"Delete","Profile",id.Value);
        else Run(db,tx,"""
            DROP TRIGGER NoAuditDelete;
            DELETE FROM AuditLogs;
            CREATE TRIGGER NoAuditDelete BEFORE DELETE ON AuditLogs
            BEGIN SELECT RAISE(ABORT,'Audit history is permanent.'); END;
            """);
        BackupVault.Validate(db,tx);
        return true;
    });

    static void DeleteAccountOpening(SqliteConnection db,SqliteTransaction tx,long accountId)
    {
        Require(Scalar(db,tx,"""
            SELECT count(*) FROM LedgerTransactions WHERE AccountId=@p0 OR OtherId=@p0
            """,accountId)==1 && Scalar(db,tx,"""
            SELECT 1 FROM LedgerTransactions j WHERE j.AccountId=@p0 AND j.Kind='Opening' AND j.OtherId IS NULL
                AND NOT EXISTS (SELECT 1 FROM LedgerEntries WHERE TransactionId=j.Id AND AccountId<>@p0)
                AND NOT EXISTS (SELECT 1 FROM JournalReceipts WHERE JournalId=j.Id)
            """,accountId)==1,"Only an unused account with a single opening entry can be deleted.");
        Run(db,tx,"""
            CREATE TEMP TABLE TargetJournals(Id INTEGER PRIMARY KEY);
            INSERT INTO TargetJournals SELECT Id FROM LedgerTransactions WHERE AccountId=@p0 AND Kind='Opening';
            """,accountId);
        DeleteScopedJournals(db,tx);
    }

    // Schema changes and deletions are a single SQLite transaction. Readers never see
    // the protections disabled, and an error rolls back both changes together.
    static void DeleteScopedJournals(SqliteConnection db,SqliteTransaction tx) => Run(db,tx,"""
        DROP TRIGGER NoEntryDelete;
        DROP TRIGGER NoJournalDelete;
        DELETE FROM LedgerEntries WHERE TransactionId IN TargetJournals;
        DELETE FROM LedgerTransactions WHERE Id IN TargetJournals;
        CREATE TRIGGER NoEntryDelete BEFORE DELETE ON LedgerEntries
        BEGIN SELECT RAISE(ABORT,'Ledger entries cannot be deleted.'); END;
        CREATE TRIGGER NoJournalDelete BEFORE DELETE ON LedgerTransactions
        BEGIN SELECT RAISE(ABORT,'Posted journals cannot be deleted.'); END;
        """);
}
