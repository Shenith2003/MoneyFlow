-- SQLite STRICT prevents coercing out-of-range integer amounts into REAL.
-- Effective timestamps are local wall-clock ticks. Audit timestamps are UTC ticks.
CREATE TABLE Profiles(
    Id INTEGER PRIMARY KEY,
    Name TEXT NOT NULL COLLATE NOCASE UNIQUE CHECK(length(trim(Name))>0),
    Business INTEGER NOT NULL CHECK(Business IN (0,1))
) STRICT;

CREATE TABLE Accounts(
    Id INTEGER PRIMARY KEY,
    Name TEXT NOT NULL COLLATE NOCASE CHECK(length(trim(Name))>0),
    Kind TEXT NOT NULL,
    ProfileId INTEGER NOT NULL REFERENCES Profiles(Id),
    Currency TEXT NOT NULL CHECK(Currency GLOB '[A-Z][A-Z][A-Z]'),
    Created INTEGER NOT NULL CHECK(Created >= 0),
    Restricted INTEGER NOT NULL CHECK(Restricted IN (0,1)),
    Archived INTEGER NOT NULL CHECK(Archived IN (0,1)),
    Closed INTEGER NOT NULL CHECK(Closed IN (0,1)),
    Color TEXT NOT NULL, Icon TEXT NOT NULL, Notes TEXT NOT NULL,
    Bank TEXT NOT NULL, Number TEXT NOT NULL,
    UNIQUE(ProfileId,Name),
    UNIQUE(Id,ProfileId,Currency)
) STRICT;
CREATE UNIQUE INDEX AccountsTransit ON Accounts(ProfileId,Currency) WHERE Kind='InTransit';
CREATE TRIGGER AccountIdentity BEFORE UPDATE OF Kind,ProfileId,Currency ON Accounts
BEGIN SELECT RAISE(ABORT,'The identity of an account cannot change.'); END;
-- A system transit account opens on the earliest pending transfer in its
-- profile and currency. Only an earlier transfer may move that date.
CREATE TRIGGER AccountOpening BEFORE UPDATE OF Created ON Accounts
WHEN OLD.Kind<>'InTransit' OR NEW.Created>OLD.Created
BEGIN SELECT RAISE(ABORT,'The opening date of an account cannot change.'); END;

CREATE TABLE SavingsContainers(
    AccountId INTEGER PRIMARY KEY REFERENCES Accounts(Id),
    Sealed INTEGER NOT NULL CHECK(Sealed IN (0,1)),
    Target INTEGER NOT NULL CHECK(Target >= 0),
    TargetDate INTEGER, Purpose TEXT NOT NULL, Location TEXT NOT NULL,
    OpenedAt INTEGER, ClosedAt INTEGER
) STRICT;

-- Entries are appended to a new journal. Marking it Posted freezes both header
-- and lines, and is impossible unless every currency independently balances.
CREATE TABLE LedgerTransactions(
    Id INTEGER PRIMARY KEY,
    Kind TEXT NOT NULL, AccountId INTEGER NOT NULL REFERENCES Accounts(Id),
    OtherId INTEGER REFERENCES Accounts(Id),
    OriginalId INTEGER REFERENCES LedgerTransactions(Id),
    Plan TEXT NOT NULL,
    Amount INTEGER NOT NULL CHECK(Amount<>0),
    Date INTEGER NOT NULL CHECK(Date>0),
    Posted INTEGER NOT NULL DEFAULT 0 CHECK(Posted IN (0,1)),
    Data TEXT NOT NULL CHECK(json_valid(Data)),
    Key TEXT UNIQUE
) STRICT;
CREATE INDEX JournalsByDate ON LedgerTransactions(Date,Id);
CREATE INDEX JournalsBySource ON LedgerTransactions(AccountId,Date);
CREATE INDEX JournalsByDestination ON LedgerTransactions(OtherId,Date);
CREATE INDEX JournalsByPlan ON LedgerTransactions(Plan) WHERE Plan<>'';
CREATE INDEX JournalsByOriginal ON LedgerTransactions(OriginalId,Kind);
CREATE INDEX Unfinished ON LedgerTransactions(Posted) WHERE Posted=0;
CREATE UNIQUE INDEX JournalUndo ON LedgerTransactions(OriginalId,Kind) WHERE Kind IN ('Reversal','Completion');
CREATE TABLE Corrections(
    OriginalId INTEGER PRIMARY KEY REFERENCES LedgerTransactions(Id),
    ReplacementId INTEGER NOT NULL UNIQUE REFERENCES LedgerTransactions(Id)
) STRICT;

CREATE TABLE LedgerEntries(
    Id INTEGER PRIMARY KEY,
    TransactionId INTEGER NOT NULL REFERENCES LedgerTransactions(Id),
    AccountId INTEGER,
    ProfileId INTEGER NOT NULL REFERENCES Profiles(Id),
    Currency TEXT NOT NULL CHECK(Currency GLOB '[A-Z][A-Z][A-Z]'),
    Amount INTEGER NOT NULL CHECK(Amount<>0),
    Date INTEGER NOT NULL CHECK(Date>0),
    Bucket TEXT NOT NULL CHECK(Bucket IN ('Account','Expense','Income','Adjustment','Exchange','Valuation','Equity')),
    Category TEXT NOT NULL,
    CHECK((Bucket='Account')=(AccountId IS NOT NULL)),
    FOREIGN KEY(AccountId,ProfileId,Currency) REFERENCES Accounts(Id,ProfileId,Currency)
) STRICT;
CREATE INDEX JournalLines ON LedgerEntries(TransactionId);
CREATE INDEX AccountHistory ON LedgerEntries(AccountId,Date,Amount);
CREATE INDEX EntriesByDate ON LedgerEntries(Date,TransactionId);
CREATE INDEX EntriesByCategory ON LedgerEntries(Bucket,Category,Date);
CREATE TRIGGER BeginUnposted BEFORE INSERT ON LedgerTransactions WHEN NEW.Posted<>0
BEGIN SELECT RAISE(ABORT,'Journals must be balanced before posting.'); END;
CREATE TRIGGER NoJournalUpdate BEFORE UPDATE ON LedgerTransactions WHEN OLD.Posted=1
BEGIN SELECT RAISE(ABORT,'Reverse a posted journal instead of changing it.'); END;
CREATE TRIGGER NoJournalDelete BEFORE DELETE ON LedgerTransactions
BEGIN SELECT RAISE(ABORT,'Posted journals cannot be deleted.'); END;
CREATE TRIGGER NewEntry BEFORE INSERT ON LedgerEntries
WHEN NOT EXISTS(SELECT 1 FROM LedgerTransactions WHERE Id=NEW.TransactionId AND Posted=0 AND Date=NEW.Date)
BEGIN SELECT RAISE(ABORT,'This journal is closed or the effective date differs.'); END;
CREATE TRIGGER NoEntryUpdate BEFORE UPDATE ON LedgerEntries
BEGIN SELECT RAISE(ABORT,'Ledger entries cannot be changed.'); END;
CREATE TRIGGER NoEntryDelete BEFORE DELETE ON LedgerEntries
BEGIN SELECT RAISE(ABORT,'Ledger entries cannot be deleted.'); END;
CREATE TRIGGER CheckBalance BEFORE UPDATE OF Posted ON LedgerTransactions WHEN NEW.Posted=1
BEGIN
    SELECT CASE WHEN NOT EXISTS(SELECT 1 FROM LedgerEntries WHERE TransactionId=NEW.Id)
        OR EXISTS(SELECT Currency FROM LedgerEntries WHERE TransactionId=NEW.Id
                  GROUP BY Currency HAVING sum(Amount)<>0)
      THEN RAISE(ABORT,'The journal is missing entries or is out of balance.') END;
END;

CREATE TABLE ExchangeRates(
    TransactionId INTEGER PRIMARY KEY REFERENCES LedgerTransactions(Id),
    FromCurrency TEXT NOT NULL, ToCurrency TEXT NOT NULL,
    Rate TEXT NOT NULL, RoundingMinor TEXT NOT NULL, GainLossMinor INTEGER NOT NULL,
    CHECK(FromCurrency<>ToCurrency)
) STRICT;

CREATE TABLE CashCounts(
    Id INTEGER PRIMARY KEY, AccountId INTEGER NOT NULL REFERENCES Accounts(Id),
    Expected INTEGER NOT NULL, Actual INTEGER NOT NULL, Date INTEGER NOT NULL,
    Notes TEXT NOT NULL, AdjustmentId INTEGER REFERENCES LedgerTransactions(Id),
    Key TEXT UNIQUE, Request TEXT NOT NULL CHECK(json_valid(Request))
) STRICT;
CREATE INDEX CountsByAccount ON CashCounts(AccountId,Date,Id);
CREATE TABLE CashCountItems(
    Id INTEGER PRIMARY KEY, CountId INTEGER NOT NULL REFERENCES CashCounts(Id),
    Value INTEGER NOT NULL CHECK(Value>0), Quantity INTEGER NOT NULL CHECK(Quantity>=0),
    Coin INTEGER NOT NULL CHECK(Coin IN (0,1)), UNIQUE(CountId,Value,Coin)
) STRICT;
CREATE INDEX CountLines ON CashCountItems(CountId);
CREATE TABLE CountTransfers(
    CountId INTEGER NOT NULL REFERENCES CashCounts(Id),
    TransactionId INTEGER NOT NULL UNIQUE REFERENCES LedgerTransactions(Id),
    PRIMARY KEY(CountId,TransactionId)
) STRICT;
CREATE TABLE AuditLogs(
    Id INTEGER PRIMARY KEY, CreatedUtc INTEGER NOT NULL, Action TEXT NOT NULL,
    Entity TEXT NOT NULL, EntityId INTEGER NOT NULL
) STRICT;
CREATE TRIGGER NoAuditUpdate BEFORE UPDATE ON AuditLogs
BEGIN SELECT RAISE(ABORT,'Audit history is permanent.'); END;
CREATE TRIGGER NoAuditDelete BEFORE DELETE ON AuditLogs
BEGIN SELECT RAISE(ABORT,'Audit history is permanent.'); END;
CREATE TABLE UserSettings(Key TEXT PRIMARY KEY, Value TEXT NOT NULL) STRICT;
