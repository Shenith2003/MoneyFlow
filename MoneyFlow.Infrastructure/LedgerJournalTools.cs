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
        using var stream=typeof(Ledger).Assembly.GetManifestResourceStream("MoneyFlow.Infrastructure.Migrations.003JournalTools.sql")
            ??throw new InvalidDataException("Missing journal tools migration.");
        using var reader=new StreamReader(stream);
        Run(db,tx,reader.ReadToEnd());
        Require(Scalar(db,tx,"SELECT MAX(Version) FROM JournalToolsSchema")==1,"This journal needs a newer version of MoneyFlow.");
    }

    public void SetMany(IReadOnlyDictionary<string,string> settings)=>Write((db,tx)=>{
        foreach(var (key,value) in settings)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(key);
            Run(db,tx,"INSERT INTO UserSettings(Key,Value) VALUES(@p0,@p1) ON CONFLICT(Key) DO UPDATE SET Value=excluded.Value",key,value);
        }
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

    private static long SaveReceipt(SqliteConnection db,SqliteTransaction tx,long journalId,Receipt receipt)
    {
        receipt.Validate();
        var digest=SHA256.HashData(receipt.Content);
        var existing=Scalar(db,tx,"""
            SELECT f.Id FROM ReceiptFiles f JOIN JournalReceipts r ON r.FileId=f.Id
            WHERE r.JournalId=@p0 AND f.Digest=@p1
            """,journalId,digest);
        if(existing>0)return existing;
        var file=Scalar(db,tx,"INSERT INTO ReceiptFiles(Name,Content,Digest) VALUES(@p0,@p1,@p2) RETURNING Id",
            receipt.Name,receipt.Content,digest);
        Run(db,tx,"INSERT INTO JournalReceipts(JournalId,FileId) VALUES(@p0,@p1)",journalId,file);
        Audit(db,tx,"Attach","Journal",journalId);
        return file;
    }

    private static void CopyReceipts(SqliteConnection db,SqliteTransaction tx,long fromId,long toId)=>
        Run(db,tx,"INSERT OR IGNORE INTO JournalReceipts(JournalId,FileId) SELECT @p0,FileId FROM JournalReceipts WHERE JournalId=@p1",toId,fromId);

    public static bool CanRemove(Posting p)=>string.IsNullOrEmpty(p.Plan)&&p.Kind is
        Kind.Expense or Kind.Income or Kind.Split or Kind.Transfer or Kind.SavingsDeposit or Kind.SavingsWithdrawal
        or Kind.AtmWithdrawal or Kind.BankDeposit or Kind.CardPurchase or Kind.ServiceCharge or Kind.InterestIncome
        or Kind.InterestExpense or Kind.Exchange or Kind.OwnerCapital or Kind.OwnerWithdrawal;

    // A mistake is cancelled at its original instant. Restoring adds a new, validated
    // posting at the same instant. The original and its inverse are always auditable.
    public long RemoveJournal(long id,string reason)=>Write((db,tx)=>{
        var old=FindJournal(db,tx,id);
        Require(CanRemove(old.Data)&&!old.Reversed,"This entry cannot be removed. Review its linked workflow.");
        Require(Scalar(db,tx,"SELECT 1 FROM BillPayments WHERE JournalId=@p0",id)==0 &&
            Scalar(db,tx,"SELECT 1 FROM CountTransfers WHERE TransactionId=@p0",id)==0,
            "Use the original workflow for linked bills or cash distributions.");
        Require(!string.IsNullOrWhiteSpace(reason),"Give a reason for removing this entry.");
        var session=new PostingSession(db,tx);
        var offset=session.Reverse(old,old.Data.Date,reason.Trim(),null);
        session.Validate();
        Run(db,tx,"INSERT INTO RemovedJournals(JournalId,OffsetId,RemovedAt) VALUES(@p0,@p1,@p2)",id,offset,DateTime.UtcNow);
        Audit(db,tx,"Remove","Journal",id);
        return offset;
    });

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
        var replacement=Post(db,tx,old.Data with{Key=null});
        CopyReceipts(db,tx,originalId,replacement);
        Run(db,tx,"UPDATE RemovedJournals SET RestoredId=@p0 WHERE JournalId=@p1",replacement,originalId);
        Audit(db,tx,"Restore","Journal",replacement);
        return replacement;
    });
}
