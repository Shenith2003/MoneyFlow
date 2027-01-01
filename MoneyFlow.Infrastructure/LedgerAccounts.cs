using Microsoft.Data.Sqlite;
using MoneyFlow.Domain;
using static MoneyFlow.Domain.Rules;

namespace MoneyFlow.Infrastructure;

public sealed record DebtGroup(long ProfileId, Contact? Person, IReadOnlyList<Account> Accounts)
{
    // Never net a receivable against a different agreement with the same person.
    public long ToReceive => Accounts.Where(a => !a.Liability).Sum(a => a.Balance);
    public long ToPay => checked(-Accounts.Where(a => a.Liability).Sum(a => a.Balance));
}

public sealed partial class Ledger
{
    static void InitializeDebtContacts(SqliteConnection db, SqliteTransaction tx)
    {
        // The original loan form stored the person/business in Plans.Name.
        // Use that original name only during migration. Subsequent renames of
        // either an account or a contact must not break its ID-based link.
        Run(db, tx, """
            CREATE TABLE DebtContacts(
                AccountId INTEGER PRIMARY KEY REFERENCES Accounts(Id),
                ContactId INTEGER NOT NULL REFERENCES Contacts(Id),
                SubmissionKey TEXT UNIQUE
            ) STRICT;
            CREATE INDEX DebtsByContact ON DebtContacts(ContactId);
            INSERT INTO Contacts(ProfileId,Name,Role,Details)
                SELECT ProfileId,trim(Name),'Personal','' FROM Plans WHERE Type='Loan' ORDER BY Id
                ON CONFLICT(ProfileId,Name) DO NOTHING;
            INSERT INTO DebtContacts(AccountId,ContactId)
                SELECT a.AccountId,c.Id FROM PlanAccounts a
                JOIN Plans p ON p.Id=a.PlanId
                JOIN Contacts c ON c.ProfileId=p.ProfileId AND c.Name=trim(p.Name)
                WHERE p.Type='Loan';
            """);
    }

    internal static (long Id, string Name) DebtPerson(SqliteConnection db, SqliteTransaction tx,
        long profileId, string name, long? contactId)
    {
        Require(!string.IsNullOrWhiteSpace(name), "Choose a person or enter a new name.");
        name = name.Trim();
        var existing = Query(db, tx, "SELECT Id,Name FROM Contacts WHERE ProfileId=@p0 AND Name=@p1",
            r => (Id: r.GetInt64(0), Name: r.GetString(1)), profileId, name).SingleOrDefault();
        Require(contactId == null || contactId > 0 && existing.Id == contactId,
            "Select a current contact in this profile.");
        if (existing.Id != 0) return existing;
        long id = Scalar(db, tx, """
            INSERT INTO Contacts(Id,ProfileId,Name,Role,Details) VALUES(@p0,@p1,@p2,'Personal','') RETURNING Id
            """, NextEntityId(db, tx, "Contact"), profileId, name);
        Audit(db, tx, "Create", "Contact", id);
        return (id, name);
    }

    internal static string DebtLabel(SqliteConnection db, SqliteTransaction tx, long profileId, string label, string key)
    {
        Require(!string.IsNullOrWhiteSpace(key), "Supply a loan submission key.");
        Require(Scalar(db, tx, "SELECT 1 FROM DebtContacts WHERE SubmissionKey=@p0", key) == 0 &&
            Scalar(db, tx, "SELECT 1 FROM LedgerTransactions WHERE Key=@p0", key) == 0,
            "This loan submission has already been recorded.");
        var taken = Query(db, tx, "SELECT Name FROM Accounts WHERE ProfileId=@p0",
            r => r.GetString(0), profileId).ToHashSet(StringComparer.OrdinalIgnoreCase);
        string candidate = label;
        for (int number = 2; taken.Contains(candidate); number++) candidate = $"{label} ({number})";
        return candidate;
    }

    internal static void LinkDebt(SqliteConnection db, SqliteTransaction tx, long accountId, long person, string? key)
    {
        Run(db, tx, """
            INSERT INTO DebtContacts(AccountId,ContactId,SubmissionKey) VALUES(@p0,@p1,@p2)
            ON CONFLICT(AccountId) DO UPDATE SET ContactId=excluded.ContactId
            """, accountId, person, key);
        Audit(db, tx, "Link", "DebtContact", accountId);
    }

    public void AssignDebt(long accountId, string name, long? contactId = null) => Write((db, tx) =>
    {
        var account = FindAccount(db, tx, accountId);
        Require(account.Kind is AccountKind.Loan or AccountKind.Receivable or AccountKind.Payable, "Choose a debt account.");
        var person = DebtPerson(db, tx, account.ProfileId, name, contactId);
        LinkDebt(db, tx, accountId, person.Id, null);
        return true;
    });

    internal static string? DebtParty(SqliteConnection db, SqliteTransaction tx, long accountId) =>
        Query(db, tx, """
            SELECT c.Name FROM DebtContacts d JOIN Contacts c ON c.Id=d.ContactId WHERE d.AccountId=@p0
            """, r => r.GetString(0), accountId).SingleOrDefault();

    public IReadOnlyList<DebtGroup> DebtGroups(long? profileId, string currency) => Read(db =>
    {
        using var tx = db.BeginTransaction(deferred: true);
        var contacts = Query(db, tx, """
            SELECT d.AccountId,c.ProfileId,c.Name,c.Role,c.Details,c.Id
            FROM DebtContacts d JOIN Contacts c ON d.ContactId=c.Id JOIN Accounts a ON a.Id=d.AccountId
            WHERE c.ProfileId=a.ProfileId AND (@p0 IS NULL OR c.ProfileId=@p0) AND a.Currency=@p1
            """, r => (Account: r.GetInt64(0), Person: new Contact(r.GetInt64(1), r.GetString(2),
                r.GetString(3), r.GetString(4), r.GetInt64(5))), profileId, currency).ToDictionary(x => x.Account, x => x.Person);
        var groups = ReadAccounts(db, tx, DateTime.MaxValue)
            .Where(a => a.Kind is AccountKind.Loan or AccountKind.Receivable or AccountKind.Payable)
            .Where(a => (profileId == null || a.ProfileId == profileId) && a.Currency == currency &&
                (!a.Archived || a.Balance != 0))
            .GroupBy(a => (a.ProfileId, Person: contacts.GetValueOrDefault(a.Id)))
            .Select(g => new DebtGroup(g.Key.ProfileId, g.Key.Person, g.OrderBy(a => a.Balance == 0)
                .ThenByDescending(a => a.Created).ThenByDescending(a => a.Id).ToArray()))
            .OrderBy(g => g.Accounts.All(a => a.Balance == 0)).ThenBy(g => g.Person == null)
            .ThenBy(g => g.Person?.Name).ThenBy(g => g.ProfileId).ToArray();
        tx.Commit();
        return groups;
    });

    private static void Audit(SqliteConnection db, SqliteTransaction tx, string action, string entity, long id)
        => Run(db, tx, "INSERT INTO AuditLogs(CreatedUtc, Action, Entity, EntityId) VALUES(@p0,@p1,@p2,@p3)",
            DateTime.UtcNow, action, entity, id);

    public string Get(string key, string fallback = "") => Read(db =>
        Query(db, null, "SELECT Value FROM UserSettings WHERE Key=@p0", r => r.GetString(0), key)
            .SingleOrDefault() ?? fallback);

    public void Set(string key, string value) => SetMany(new Dictionary<string,string>{{key,value}});

    private static void SaveSetting(SqliteConnection db,SqliteTransaction tx,string key,string value)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(key);
        Run(db, tx, """
            INSERT INTO UserSettings(Key,Value) VALUES(@p0,@p1)
            ON CONFLICT(Key) DO UPDATE SET Value=excluded.Value
            """, key, value);
    }

    public IReadOnlyList<Profile> Profiles() => Read(db =>
        Query(db, null, "SELECT Id, Name, Business FROM Profiles ORDER BY Id",
            r => new Profile(r.GetInt64(0), r.GetString(1), r.GetBoolean(2))));

    public long CreateProfile(string name, bool business) => Write((db, tx) => InsertProfile(db,tx,name,business));

    public long CreateWorkspace(string name,bool business,string currency,string language)=>Write((db,tx)=>{
        Require(Scalar(db,tx,"SELECT COUNT(*) FROM Profiles")==0,"This workspace already has a profile.");
        Require(currency.Length==3&&currency.All(char.IsAsciiLetterUpper),"Choose a three-letter currency.");
        Require(language is "English" or "සිංහල","Choose a supported language.");
        var id=InsertProfile(db,tx,name,business);
        SaveSetting(db,tx,"profile",id.ToString(System.Globalization.CultureInfo.InvariantCulture));
        SaveSetting(db,tx,"currency",currency);
        SaveSetting(db,tx,"language",language);
        return id;
    });

    private static long InsertProfile(SqliteConnection db,SqliteTransaction tx,string name,bool business)
    {
        Require(!string.IsNullOrWhiteSpace(name), "Enter a profile name.");
        Require(Scalar(db, tx, "SELECT Id FROM Profiles WHERE Name=@p0", name.Trim()) == 0,
            "This profile name is already in use.");
        var id = Scalar(db, tx, "INSERT INTO Profiles(Id,Name,Business) VALUES(@p0,@p1,@p2) RETURNING Id",
            NextEntityId(db,tx,"Profile"), name.Trim(), business);
        Audit(db, tx, "Create", "Profile", id);
        return id;
    }

    const string AccountFields = """
        SELECT a.Id,a.Name,a.Kind,a.ProfileId,a.Currency,a.Created,a.Restricted,a.Archived,a.Closed,
            a.Color,a.Icon,a.Notes,a.Bank,a.Number,COALESCE(s.Sealed,0),COALESCE(s.Target,0),
            s.TargetDate,COALESCE(s.Purpose,''),COALESCE(s.Location,''),
        """;

    private static Account MapAccount(SqliteDataReader r) =>
        new(r.GetString(1), Enum.Parse<AccountKind>(r.GetString(2)), r.GetInt64(3), r.GetString(4),
            r.GetInt64(0), r.GetInt64(19), new(r.GetInt64(5)), r.GetBoolean(6),
            r.GetBoolean(14), r.GetBoolean(7), r.GetBoolean(8), r.GetInt64(15),
            r.IsDBNull(16) ? null : new(r.GetInt64(16)), r.GetString(9), r.GetString(10), r.GetString(11),
            r.GetString(12), r.GetString(13), r.GetString(17), r.GetString(18),
            r.IsDBNull(20) ? null : new(r.GetInt64(20)), r.IsDBNull(21) ? null : r.GetInt64(21));

    private static Account FindAccount(SqliteConnection db, SqliteTransaction tx, long id) =>
        Query(db, tx, AccountFields + """
            0,NULL,NULL FROM Accounts a LEFT JOIN SavingsContainers s ON s.AccountId=a.Id WHERE a.Id=@p0
            """, MapAccount, id).SingleOrDefault() ?? throw new InvalidOperationException("Choose an existing account.");

    public IReadOnlyList<Account> Accounts(DateTime? asOf = null) =>
        Read(db=>ReadAccounts(db,null,asOf??DateTime.MaxValue));

    private static List<Account> ReadAccounts(SqliteConnection db, SqliteTransaction? tx, DateTime asOf) =>
        Query(db, tx, AccountFields + """
            COALESCE((SELECT SUM(Amount) FROM LedgerEntries WHERE AccountId=a.Id AND Date<=@p0),0),
            c.Date,c.Actual
            FROM Accounts a
            LEFT JOIN SavingsContainers s ON s.AccountId=a.Id
            LEFT JOIN CashCounts c ON c.Id=(SELECT Id FROM CashCounts
                WHERE AccountId=a.Id AND Date<=@p0 ORDER BY Date DESC,Id DESC LIMIT 1)
            WHERE a.Created<=@p0 ORDER BY a.Id
            """, MapAccount, asOf);

    private static void ValidateAccount(SqliteConnection db, SqliteTransaction tx, Account account)
    {
        Require(Enum.IsDefined(account.Kind), "Choose an account type.");
        Require(!string.IsNullOrWhiteSpace(account.Name), "Enter an account name.");
        Require(account.Currency.Length == 3 && account.Currency.All(char.IsAsciiLetterUpper),
            "Enter a three-letter currency code.");
        Require(!account.Sealed || account.Physical, "Only a physical savings container can be sealed.");
        Require(account.Target >= 0, "The savings target cannot be negative.");
        Require(account.TargetDate is null || account.TargetDate.Value.Date >= account.Created.Date,
            "The target cannot precede the opening date.");
        Require(Scalar(db, tx, "SELECT Id FROM Profiles WHERE Id=@p0", account.ProfileId) != 0, "Select a profile.");
        Require(Scalar(db, tx, "SELECT Id FROM Accounts WHERE Name=@p0 AND ProfileId=@p1 AND Id<>@p2",
            account.Name.Trim(), account.ProfileId, account.Id) == 0, "This profile already has an account with this name.");
    }

    private static void SaveContainer(SqliteConnection db, SqliteTransaction tx, Account account)
    {
        if (!account.Physical) return;
        Run(db, tx, """
            INSERT INTO SavingsContainers(AccountId, Sealed, Target, TargetDate, Purpose, Location)
            VALUES(@p0,@p1,@p2,@p3,@p4,@p5)
            ON CONFLICT(AccountId) DO UPDATE SET Sealed=excluded.Sealed,Target=excluded.Target,
                TargetDate=excluded.TargetDate,Purpose=excluded.Purpose,Location=excluded.Location
            """, account.Id, account.Sealed, account.Target, account.TargetDate, account.Purpose, account.Location);
    }

    public long CreateAccount(Account account, long opening = 0) =>
        Write((db, tx) => CreateAccount(db, tx, account, opening));

    internal long CreateAccount(SqliteConnection db, SqliteTransaction tx, Account account, long opening = 0)
    {
        Require(account.Id == 0 && account.Balance == 0, "Provide the initial balance as an opening entry.");
        Require(!account.Archived && !account.Closed, "Create an active account.");
        Require(account.Kind != AccountKind.InTransit, "Pending transfers automatically create in-transit accounts.");
        Require(account.Liability ? opening <= 0 : opening >= 0,
            "Opening assets must be positive or zero. Opening debts use negative amounts.");
        var id = InsertAccount(db, tx, account);
        if (opening != 0)
        {
            var session = new PostingSession(db, tx);
            var a = session.Account(id);
            session.Post(new Posting(Kind.Opening, id, opening, a.Created, Description: "Opening balance"), opening: true);
            session.Validate();
        }
        return id;
    }

    private static long InsertAccount(SqliteConnection db, SqliteTransaction tx, Account account)
    {
        var a = account with { Currency = account.Currency.ToUpperInvariant().Trim(),
            Created = account.Created == default ? DateTime.Today : account.Created };
        ValidateAccount(db, tx, a);
        var id = Scalar(db, tx, """
            INSERT INTO Accounts(Name,Kind,ProfileId,Currency,Created,Restricted,Archived,Closed,Color,Icon,Notes,Bank,Number,Id)
            VALUES(@p0,@p1,@p2,@p3,@p4,@p5,0,0,@p6,@p7,@p8,@p9,@p10,@p11) RETURNING Id
            """, a.Name.Trim(), a.Kind, a.ProfileId, a.Currency, a.Created, a.Restricted,
            a.Color, a.Icon, a.Notes, a.Bank, a.Number, NextEntityId(db, tx, "Account"));
        SaveContainer(db, tx, a with { Id = id });
        Audit(db, tx, "Create", "Account", id);
        return id;
    }

    public void UpdateAccount(Account account) => Write((db, tx) =>
    {
        var old = FindAccount(db, tx, account.Id);
        Require(old.Kind != AccountKind.InTransit, "In-transit accounts are managed automatically.");
        Require(old.Kind == account.Kind && old.ProfileId == account.ProfileId &&
            old.Currency == account.Currency && old.Created == account.Created,
            "Account type, currency, profile and opening date cannot change after creation.");
        Require(!old.Sealed || account.Sealed, "Use the opening and counting wizard to open a sealed container.");
        Require(old.Closed == account.Closed, "Close a container through the opening wizard.");
        Require(!old.Closed || !account.Sealed, "A closed container cannot be sealed.");
        if (account.Archived || account.Sealed != old.Sealed) CheckNoPending(db, tx, old.Id);
        ValidateAccount(db, tx, account);
        Run(db, tx, """
            UPDATE Accounts SET Name=@p1, Restricted=@p2, Archived=@p3, Color=@p4,
                Icon=@p5, Notes=@p6, Bank=@p7, Number=@p8 WHERE Id=@p0
            """, old.Id, account.Name.Trim(), account.Restricted, account.Archived,
            account.Color, account.Icon, account.Notes, account.Bank, account.Number);
        SaveContainer(db, tx, account);
        Audit(db, tx, old.Archived == account.Archived ? "Edit" : account.Archived ? "Archive" : "Restore",
            "Account", account.Id);
        return true;
    });

    private static void CheckNoPending(SqliteConnection db, SqliteTransaction tx, long accountId) =>
        Require(Scalar(db, tx, """
            SELECT 1 FROM LedgerTransactions p
            WHERE p.Kind='Pending' AND (p.AccountId=@p0 OR p.OtherId=@p0)
              AND NOT EXISTS(SELECT 1 FROM LedgerTransactions c
                WHERE c.OriginalId=p.Id AND c.Kind IN ('Completion','Reversal')) LIMIT 1
            """, accountId) == 0, "Complete or reverse pending transfers first.");
}
