-- An independent module revision keeps version 1/2 backup restoration compatible.
CREATE TABLE IF NOT EXISTS JournalToolsSchema(Version INTEGER PRIMARY KEY) STRICT;
INSERT OR IGNORE INTO JournalToolsSchema VALUES(1);
CREATE TABLE IF NOT EXISTS ReceiptFiles(
    Id INTEGER PRIMARY KEY,
    Name TEXT NOT NULL CHECK(length(Name) BETWEEN 1 AND 200),
    Content BLOB NOT NULL CHECK(length(Content) BETWEEN 1 AND 16777216),
    Digest BLOB NOT NULL CHECK(length(Digest)=32)
) STRICT;
CREATE TABLE IF NOT EXISTS JournalReceipts(
    JournalId INTEGER NOT NULL REFERENCES LedgerTransactions(Id),
    FileId INTEGER NOT NULL REFERENCES ReceiptFiles(Id),
    PRIMARY KEY(JournalId,FileId)
) STRICT;
CREATE INDEX IF NOT EXISTS JournalsByFile ON JournalReceipts(FileId);
CREATE TABLE IF NOT EXISTS RemovedJournals(
    JournalId INTEGER PRIMARY KEY REFERENCES LedgerTransactions(Id),
    OffsetId INTEGER NOT NULL UNIQUE REFERENCES LedgerTransactions(Id),
    RemovedAt INTEGER NOT NULL,
    RestoredId INTEGER UNIQUE REFERENCES LedgerTransactions(Id)
) STRICT;
CREATE INDEX IF NOT EXISTS Recoverable ON RemovedJournals(RemovedAt) WHERE RestoredId IS NULL;
CREATE TABLE IF NOT EXISTS CategoryPaths(
    Id INTEGER PRIMARY KEY, ProfileId INTEGER NOT NULL REFERENCES Profiles(Id),
    Parent TEXT NOT NULL COLLATE NOCASE, Child TEXT NOT NULL COLLATE NOCASE,
    UNIQUE(ProfileId,Parent,Child)
) STRICT;
CREATE TRIGGER IF NOT EXISTS ReceiptFrozen BEFORE UPDATE ON ReceiptFiles
BEGIN SELECT RAISE(ABORT,'A journal receipt cannot be edited.'); END;
CREATE TRIGGER IF NOT EXISTS ReceiptPermanent BEFORE DELETE ON ReceiptFiles
WHEN EXISTS(SELECT 1 FROM JournalReceipts WHERE FileId=OLD.Id)
BEGIN SELECT RAISE(ABORT,'A journal receipt cannot be deleted.'); END;
