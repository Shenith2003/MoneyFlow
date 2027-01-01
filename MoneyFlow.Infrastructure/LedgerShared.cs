using MoneyFlow.Domain;
using static MoneyFlow.Domain.Rules;

namespace MoneyFlow.Infrastructure;

public record Contact(long ProfileId, string Name, string Role, string Details, long Id=0);
public sealed partial class Ledger
{
    public IReadOnlyList<Contact> Contacts(long? profileId = null) => Read(db =>
        Query(db,null,"SELECT ProfileId,Name,Role,Details,Id FROM Contacts WHERE @p0 IS NULL OR ProfileId=@p0 ORDER BY Name",
            r=>new Contact(r.GetInt64(0),r.GetString(1),r.GetString(2),r.GetString(3),r.GetInt64(4)),profileId));

    public long SaveContact(Contact contact) => Write((db,tx)=>{
        Require(!string.IsNullOrWhiteSpace(contact.Name),"Enter a name.");
        var id=contact.Id;
        if(id==0)
            id=Scalar(db,tx,"INSERT INTO Contacts(ProfileId,Name,Role,Details,Id) VALUES(@p0,@p1,@p2,@p3,@p4) RETURNING Id",
                contact.ProfileId,contact.Name.Trim(),contact.Role,contact.Details,NextEntityId(db,tx,"Contact"));
        else
        {
            Require(Scalar(db,tx,"SELECT 1 FROM Contacts WHERE Id=@p0 AND ProfileId=@p1",id,contact.ProfileId)==1,"Choose an existing contact.");
            Run(db,tx,"UPDATE Contacts SET Name=@p0,Role=@p1,Details=@p2 WHERE Id=@p3",
                contact.Name.Trim(),contact.Role,contact.Details,id);
        }
        Audit(db,tx,contact.Id==0?"Create":"Edit","Contact",id);
        return id;
    });

    public void SetShares(long accountId, IReadOnlyDictionary<long,int> shares) => Write((db,tx)=>{
        var a=FindAccount(db,tx,accountId);
        CheckAccess(a,DateTime.Now);
        Require(a.Liquid,"Select an active liquid asset.");
        Require(shares.All(x=>x.Key!=a.ProfileId && x.Value is >=0 and <10000) && shares.Values.Sum()<10000,
            "Secondary shares must total less than 100%. The owner retains the remainder.");
        var change=Scalar(db,tx,"INSERT INTO AllocationChanges(AccountId,Effective,Id) VALUES(@p0,@p1,@p2) RETURNING Id",
            a.Id,DateTime.Now.Ticks,NextEntityId(db,tx,"AllocationChanges"));
        foreach(var item in shares.Where(x=>x.Value>0))
            Run(db,tx,"INSERT INTO AccountShares(ChangeId,ProfileId,BasisPoints) VALUES(@p0,@p1,@p2)",change,item.Key,item.Value);
        Audit(db,tx,"Allocate","AllocationChanges",change);
        return change;
    });

    public IReadOnlyDictionary<long, int> Shares(long accountId, DateTime? asOf=null) => Read(db =>
        Query(db,null,"""
            SELECT ProfileId,BasisPoints FROM AccountShares WHERE ChangeId=(
                SELECT Id FROM AllocationChanges WHERE AccountId=@p0 AND Effective<=@p1
                ORDER BY Effective DESC,Id DESC LIMIT 1
            )
            """,r=>(Id:r.GetInt64(0),Points:r.GetInt32(1)),accountId,asOf??DateTime.MaxValue).ToDictionary(x=>x.Id,x=>x.Points));

    // For reporting only. Shares are truncated to minor units individually. All
    // rounding residue stays with the owner. Actual ledger ownership never changes.
    public IReadOnlyList<BalanceShare> Allocations(DateTime? asOf=null)
    {
        var when=asOf??DateTime.Now;
        var all=Accounts(when);
        var changes=Read(db=>Query(db,null,"""
            SELECT c.AccountId,s.ProfileId,s.BasisPoints
            FROM AllocationChanges c JOIN AccountShares s ON c.Id=s.ChangeId
            WHERE c.Id=(SELECT Id FROM AllocationChanges WHERE AccountId=c.AccountId
                AND Effective<=@p0 ORDER BY Effective DESC,Id DESC LIMIT 1)
            """,r=>(Account:r.GetInt64(0),Profile:r.GetInt64(1),Points:r.GetInt32(2)),when))
            .ToLookup(s=>s.Account);
        var rows=new List<BalanceShare>();
        foreach(var a in all)
        {
            long left=a.Balance; int owner=10000;
            foreach(var s in changes[a.Id])
            {
                long part=(long)(a.Balance*(decimal)s.Points/10000);
                rows.Add(new(a,s.Profile,s.Points,part));
                left-=part; owner-=s.Points;
            }
            rows.Add(new(a,a.ProfileId,owner,left));
        }
        return rows;
    }
}
public record BalanceShare(Account Account, long ProfileId, int BasisPoints, long Amount);
