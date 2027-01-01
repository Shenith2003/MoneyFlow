using MoneyFlow.Domain;
using Microsoft.Data.Sqlite;
using System.Security.Cryptography;
using System.Text.Json;
using static MoneyFlow.Domain.Rules;

namespace MoneyFlow.Infrastructure;

public record ReceiptInfo(long Id,string Name,int Size);
public record RemovedJournal(long Id,Posting Original,DateTime RemovedAt,string Reason);
public record CategoryPath(long ProfileId,string Parent,string Child)
{
    public string Label=>Child.Length==0?Parent:$"{Parent} / {Child}";
}

public sealed partial class Ledger
{
    private static void InitializeJournalTools(SqliteConnection db, SqliteTransaction tx)
    {
        // Existing workspaces prohibited deletion even after the last link was
        // removed. Replace that trigger in the same transaction as the migration.
        if(Scalar(db,tx,"SELECT 1 FROM sqlite_master WHERE type='trigger' AND name='ReceiptPermanent' AND instr(sql,'WHEN EXISTS')=0")==1)
            Run(db,tx,"DROP TRIGGER ReceiptPermanent");
        ApplyMigration(db,tx,"003JournalTools.sql");
        Require(Scalar(db,tx,"SELECT MAX(Version) FROM JournalToolsSchema")==1,"This journal needs a newer version of MoneyFlow.");
    }

    public void SetMany(IReadOnlyDictionary<string,string> settings)=>Write((db,tx)=>{
        foreach(var (key,value) in settings)SaveSetting(db,tx,key,value);
        return true;
    });

    public List<CategoryPath> Categories(long profileId)=>Read(db=>Query(db,null,
        "SELECT Parent,Child FROM CategoryPaths WHERE ProfileId=@p0 ORDER BY Parent,Child",
        r=>new CategoryPath(profileId,r.GetString(0),r.GetString(1)),profileId));

    public void SaveCategories(long profileId,IEnumerable<CategoryPath> paths)=>Write((db,tx)=>{
        Require(Scalar(db,tx,"SELECT COUNT(*) FROM Profiles WHERE Id=@p0",profileId)==1,"Choose a profile.");
        Run(db,tx,"DELETE FROM CategoryPaths WHERE ProfileId=@p0",profileId);
        foreach(var p in paths)
        {
            Require(p.ProfileId==profileId && p.Parent.Trim().Length is >0 and <=80 && p.Child.Trim().Length<=80
                && !(p.Parent+p.Child).Contains('/'),"Each category needs one parent and at most one subcategory.");
            Run(db,tx,"INSERT INTO CategoryPaths(ProfileId,Parent,Child) VALUES(@p0,@p1,@p2)",profileId,p.Parent.Trim(),p.Child.Trim());
        }
        Audit(db,tx,"Categories","Profile",profileId);
        return true;
    });

    public List<ReceiptInfo> Receipts(long id)=>Read(db=>Query(db,null,"""
        SELECT f.Id,f.Name,length(f.Content) FROM ReceiptFiles f JOIN JournalReceipts r ON f.Id=r.FileId
        WHERE r.JournalId=@p0 ORDER BY f.Id
        """,r=>new ReceiptInfo(r.GetInt64(0),r.GetString(1),r.GetInt32(2)),id));

    public Receipt ReadReceipt(long journalId,long fileId)=>Read(db=>Query(db,null,"""
        SELECT f.Name,f.Content,f.Digest FROM ReceiptFiles f JOIN JournalReceipts r ON f.Id=r.FileId
        WHERE r.JournalId=@p0 AND f.Id=@p1
        """,r=>{
            var receipt=new Receipt(r.GetString(0),(byte[])r.GetValue(1));
            receipt.Validate();
            Require(SHA256.HashData(receipt.Content).AsSpan().SequenceEqual((byte[])r.GetValue(2)),"The attachment is damaged.");
            return receipt;
        },journalId,fileId).Single());

    public long Attach(long journalId,Receipt receipt)=>Write((db,tx)=>SaveReceipt(db,tx,journalId,receipt));

    public void DeleteReceipt(long journalId,long fileId)=>Write((db,tx)=>{
        DetachReceipt(db,tx,journalId,fileId);
        return true;
    });

    public long ReplaceReceipt(long journalId,long fileId,Receipt replacement)=>Write((db,tx)=>{
        replacement.Validate();
        Require(Scalar(db,tx,"""
            SELECT 1 FROM ReceiptFiles f JOIN JournalReceipts r ON f.Id=r.FileId
            WHERE r.JournalId=@p0 AND f.Id<>@p1 AND f.Digest=@p2
            """,journalId,fileId,SHA256.HashData(replacement.Content))==0,
            "That receipt is already attached to this transaction.");
        DetachReceipt(db,tx,journalId,fileId);
        return SaveReceipt(db,tx,journalId,replacement);
    });

    private static void DetachReceipt(SqliteConnection db,SqliteTransaction tx,long journalId,long fileId)
    {
        Require(Scalar(db,tx,"DELETE FROM JournalReceipts WHERE JournalId=@p0 AND FileId=@p1 RETURNING 1",journalId,fileId)==1,
            "This receipt is no longer attached. Reopen the transaction.");
        Audit(db,tx,"Detach","Journal",journalId);
        // A correction or restored posting can still reference the same file.
        if(Scalar(db,tx,"""
            DELETE FROM ReceiptFiles WHERE Id=@p0 AND NOT EXISTS
                (SELECT 1 FROM JournalReceipts WHERE FileId=@p0) RETURNING 1
            """,fileId)==1)
            Audit(db,tx,"Delete","Receipt",fileId);
    }

    private static long SaveReceipt(SqliteConnection db,SqliteTransaction tx,long journalId,Receipt receipt)
    {
        receipt.Validate();
        var digest=SHA256.HashData(receipt.Content);
        var existing=Scalar(db,tx,"""
            SELECT f.Id FROM ReceiptFiles f JOIN JournalReceipts r ON r.FileId=f.Id
            WHERE r.JournalId=@p0 AND f.Digest=@p1
            """,journalId,digest);
        if(existing>0)return existing;
        var file=Scalar(db,tx,"INSERT INTO ReceiptFiles(Id,Name,Content,Digest) VALUES(@p0,@p1,@p2,@p3) RETURNING Id",
            NextEntityId(db,tx,"Receipt"),receipt.Name,receipt.Content,digest);
        Run(db,tx,"INSERT INTO JournalReceipts(JournalId,FileId) VALUES(@p0,@p1)",journalId,file);
        Audit(db,tx,"Attach","Journal",journalId);
        return file;
    }

    private static void CopyReceipts(SqliteConnection db,SqliteTransaction tx,long fromId,long toId)=>
        Run(db,tx,"""
            INSERT OR IGNORE INTO JournalReceipts(JournalId,FileId)
            SELECT @p0,src.Id FROM JournalReceipts r JOIN ReceiptFiles src ON src.Id=r.FileId
            WHERE r.JournalId=@p1 AND NOT EXISTS(
                SELECT 1 FROM JournalReceipts s JOIN ReceiptFiles dst ON dst.Id=s.FileId
                WHERE s.JournalId=@p0 AND dst.Digest=src.Digest)
            """,toId,fromId);

    private const string LinkedJournalIds="""
        SELECT JournalId AS Id FROM BillPayments UNION SELECT TransactionId FROM CountTransfers
        UNION SELECT AdjustmentId FROM CashCounts WHERE AdjustmentId IS NOT NULL
        """;

    public HashSet<long> LinkedJournals()=>Read(db=>Query(db,null,LinkedJournalIds,r=>r.GetInt64(0)).ToHashSet());

    private static void CheckIndependentJournal(SqliteConnection db,SqliteTransaction tx,Journal old)
    {
        Require(!old.Completed && CanRemove(old.Data) && !old.Reversed,
            "This entry cannot be changed. Review its linked workflow.");
        Require(Scalar(db,tx,"SELECT 1 FROM ("+LinkedJournalIds+") WHERE Id=@p0",old.Id)==0,
            "Use the original workflow for linked bills or cash counts.");
    }

    public static bool CanRemove(Posting p)=>string.IsNullOrEmpty(p.Plan)&&p.Kind is
        Kind.Expense or Kind.Income or Kind.Split or Kind.Transfer or Kind.SavingsDeposit or Kind.SavingsWithdrawal
        or Kind.AtmWithdrawal or Kind.BankDeposit or Kind.CardPurchase or Kind.ServiceCharge or Kind.InterestIncome
        or Kind.InterestExpense or Kind.Exchange or Kind.OwnerCapital or Kind.OwnerWithdrawal or Kind.Pending
        or Kind.CardSettlement or Kind.Refund or Kind.LoanGiven or Kind.LoanReceived or Kind.PrincipalPaid
        or Kind.PrincipalReceived or Kind.Advance or Kind.Reimbursement or Kind.Adjustment or Kind.Valuation;

    // A mistake is cancelled at its original instant. Restoring adds a new, validated
    // posting at the same instant. The original and its inverse are always auditable.
    public long RemoveJournal(long id,string reason)=>Write((db,tx)=>{
        var old=FindJournal(db,tx,id);
        CheckIndependentJournal(db,tx,old);
        Require(!string.IsNullOrWhiteSpace(reason),"Give a reason for removing this entry.");
        var session=new PostingSession(db,tx);
        var offset=session.Reverse(old,old.Data.Date,reason.Trim(),null);
        session.Validate();
        Run(db,tx,"INSERT INTO RemovedJournals(JournalId,OffsetId,RemovedAt) VALUES(@p0,@p1,@p2)",id,offset,DateTime.UtcNow);
        Audit(db,tx,"Remove","Journal",id);
        return offset;
    });

    // The working register hides both sides. Statements retain the full trail.
    public HashSet<long> DeletedEntryIds()=>Read(db=>Query(db,null,"""
        SELECT JournalId FROM RemovedJournals UNION ALL SELECT OffsetId FROM RemovedJournals
        """, r=>r.GetInt64(0)).ToHashSet());

    public List<RemovedJournal> Removed()=>Read(db=>Query(db,null,"""
        SELECT d.JournalId,t.Data,d.RemovedAt,r.Data FROM RemovedJournals d
        JOIN LedgerTransactions t ON t.Id=d.JournalId JOIN LedgerTransactions r ON r.Id=d.OffsetId
        WHERE d.RestoredId IS NULL ORDER BY d.RemovedAt DESC
        """,r=>new RemovedJournal(r.GetInt64(0),JsonSerializer.Deserialize<Posting>(r.GetString(1))!,
            new DateTime(r.GetInt64(2),DateTimeKind.Utc).ToLocalTime(),JsonSerializer.Deserialize<Posting>(r.GetString(3))!.Description)));

    public long RestoreJournal(long originalId)=>Write((db,tx)=>{
        Require(Scalar(db,tx,"SELECT 1 FROM RemovedJournals WHERE JournalId=@p0 AND RestoredId IS NULL",originalId)==1,
            "This entry has already been restored or is unavailable.");
        var old=FindJournal(db,tx,originalId);
        Require(CanRemove(old.Data)&&old.Reversed,"Invalid recovery record.");
        var data=old.Data with{Key=null};
        if(data.Kind==Kind.Refund&&data.OriginalId is long expenseId)
        {
            // A restored purchase has a fresh journal ID. Follow exact restores
            // only. A corrected/replaced purchase must be reviewed separately.
            while(true)
            {
                var restored=Scalar(db,tx,"SELECT RestoredId FROM RemovedJournals WHERE JournalId=@p0",expenseId);
                if(restored==0)break;
                Require(restored>expenseId,"Invalid recovery record.");
                expenseId=restored;
            }
            Require(!FindJournal(db,tx,expenseId).Reversed,"Restore the original purchase before restoring its refund.");
            data=data with{OriginalId=expenseId};
        }
        var replacement=Post(db,tx,data);
        CopyReceipts(db,tx,originalId,replacement);
        Run(db,tx,"UPDATE RemovedJournals SET RestoredId=@p0 WHERE JournalId=@p1",replacement,originalId);
        Audit(db,tx,"Restore","Journal",replacement);
        return replacement;
    });
}
