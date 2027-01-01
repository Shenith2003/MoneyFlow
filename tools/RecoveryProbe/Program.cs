using System.Collections;
using MoneyFlow.Domain;
using MoneyFlow.Infrastructure;

// Only the test script supplies this layout. No production paths or user input
// are accepted. Each phase starts in a separate process with fresh connections.
var run = new DirectoryInfo(AppContext.BaseDirectory).Parent!;
if (args.Length != 2 || !Guid.TryParseExact(args[1], "N", out _) ||
    run.Name != "recovery-" + args[1] || run.Parent?.Name != "artifacts" ||
    run.Attributes.HasFlag(FileAttributes.ReparsePoint))
    throw new InvalidOperationException("Launch this helper through scripts/Test-InterruptedWrite.ps1.");

string database = Path.Combine(run.FullName, "fixture.db");
string journal = database + "-journal";
const string password = "disposable fixture passphrase";
var day = new DateTime(2025, 1, 2);

try
{
    switch (args[0])
    {
        case "writing":
            Check(!File.Exists(database), "Expected an empty test directory.");
            var ledger = new Ledger(database);
            long profile = ledger.CreateWorkspace("Recovery fixture", false, "LKR", "English");
            long wallet = ledger.CreateAccount(new("Cash", AccountKind.Wallet, profile, Created: day), 100_000);
            ledger.Post(new Posting(Kind.Expense, wallet, 5_000, day, Key: "committed")
                { NewReceipt = new("original.csv", "expense,5000"u8.ToArray()) });
            ledger.Reconcile(new(wallet, 95_000, 95_000, day, Items: [new(5_000, 19, false)]));
            var vault = new BackupVault(database);
            string archive = vault.Create(run.FullName, password);
            Check(vault.Verify(archive, password) == 2, "Initial archive verification failed.");
            var original = File.ReadAllBytes(database);
            ledger.PostBatch(new InterruptedBatch(Batch(wallet), () =>
            {
                // Prove that some original pages actually changed on disk
                // and SQLite has a rollback journal before allowing a kill.
                using var file = File.Open(database, FileMode.Open, FileAccess.Read,
                    FileShare.ReadWrite | FileShare.Delete);
                var changed = new byte[original.Length];
                file.ReadExactly(changed);
                long bytes = new FileInfo(journal).Length;
                Check(!changed.AsSpan().SequenceEqual(original) && bytes > 4096,
                    "Dirty pages have not spilled into the original database.");
                Pause($"Uncommitted pages reached disk. Rollback journal {bytes} bytes.");
            }));
            throw new InvalidOperationException("The interrupted batch unexpectedly returned.");

        case "committed":
            Check(new FileInfo(journal).Length > 4096, "Missing post-crash rollback journal.");
            var recovered = new Ledger(database);
            Validate(recovered, false);
            Check(!File.Exists(journal), "Hot journal was not recovered.");
            var retry = Batch(recovered.Accounts().Single().Id);
            Check(recovered.PostBatch(retry).Count == retry.Length, "Retry returned an incomplete batch.");
            Pause("Rollback preserved 2 journals and the 95000 balance. Retry committed all 4 new entries.");
            break;

        case "verify":
            var reopened = new Ledger(database);
            Validate(reopened, true);
            var ids = reopened.History().Where(row => row.Data.Key?.StartsWith("batch-") == true)
                .Select(row => row.Id).Order().ToArray();
            var replay = reopened.PostBatch(Batch(reopened.Accounts().Single().Id));
            Check(ids.SequenceEqual(replay.Order()), "Retry after lost acknowledgement duplicated a posting.");
            Validate(reopened, true);
            string before = run.GetFiles("*.mfb").Single().FullName;
            var backup = new BackupVault(database);
            Check(backup.Verify(before, password) == 2, "Original archive is unreadable after interruption.");
            string safety = backup.Restore(before, password, run.FullName);
            Validate(new Ledger(database), false);
            string other = Path.Combine(run.FullName, "independent.db");
            _ = new Ledger(other);
            var portable = new BackupVault(other);
            Check(portable.Verify(safety, password) == 6, "Safety backup is missing committed entries.");
            portable.Restore(safety, password, run.FullName);
            Validate(new Ledger(other), true);
            Check(run.GetFiles(".snapshot-*").Length == 0 && run.GetFiles("*.partial").Length == 0,
                "Incomplete archive files remain.");
            Console.WriteLine($"PASS .NET {Environment.Version}. Durable retry held 6 journals, 5 receipts, " +
                "one cash count and balance 94000. No duplicate entries. Both archives restored.");
            break;

        default: throw new ArgumentException("Unknown test phase.");
    }
    return 0;
}
catch (Exception ex)
{
    Console.Error.WriteLine(ex);
    return 1;
}

void Pause(string evidence)
{
    string marker = Path.Combine(run.FullName, args[0] + ".ready");
    File.WriteAllText(marker + ".tmp", evidence);
    File.Move(marker + ".tmp", marker);
    Thread.Sleep(TimeSpan.FromMinutes(2));
    throw new TimeoutException("The test runner did not interrupt the writer.");
}

Posting[] Batch(long account) => Enumerable.Range(1, 4).Select(index =>
{
    var content = new byte[2 * 1024 * 1024 + index];
    Array.Fill(content, (byte)index);
    return new Posting(Kind.Expense, account, index * 100, day.AddMinutes(index), Key: $"batch-{index}")
        { NewReceipt = new($"receipt-{index}.pdf", content) };
}).ToArray();

void Validate(Ledger ledger, bool committed)
{
    ledger.Verify();
    var wallet = ledger.Accounts().Single();
    Check(wallet.Balance == (committed ? 94_000 : 95_000), "Wrong recovered balance.");
    Check(ledger.Counts(wallet.Id).Single().Items.Single() == new CountItem(5_000, 19, false),
        "Committed cash count was lost.");
    var history = ledger.History();
    Check(history.Count == (committed ? 6 : 2), "Unexpected journal count.");
    var original = history.Single(j => j.Data.Key == "committed");
    VerifyReceipt(original.Id, new Receipt("original.csv", "expense,5000"u8.ToArray()));
    if (committed)
        foreach (var request in Batch(wallet.Id))
        {
            var row = history.Single(j => j.Data.Key == request.Key);
            Check(row.Data.Amount == request.Amount, "Incorrect expense amount.");
            VerifyReceipt(row.Id, request.NewReceipt!);
        }
    using var db = ledger.Open();
    using var query = db.CreateCommand();
    query.CommandText = "SELECT COUNT(*) FROM ReceiptFiles";
    Check((long)query.ExecuteScalar()! == (committed ? 5 : 1), "Unexpected receipt count.");

    void VerifyReceipt(long journalId, Receipt expected)
    {
        var file = ledger.Receipts(journalId).Single();
        var receipt = ledger.ReadReceipt(journalId, file.Id);
        Check(receipt.Name == expected.Name && receipt.Content.AsSpan().SequenceEqual(expected.Content),
            "Receipt content did not survive recovery.");
    }
}

static void Check(bool ok, string message)
{
    if (!ok) throw new InvalidDataException(message);
}

// Ledger.PostBatch enumerates its input inside the transaction. Waiting on
// the final element interrupts a real posting operation without test hooks.
sealed class InterruptedBatch(Posting[] entries, Action pause) : IReadOnlyList<Posting>
{
    public int Count => entries.Length;
    public Posting this[int index] => entries[index];
    public IEnumerator<Posting> GetEnumerator()
    {
        for (int index = 0; index < Count; index++)
        {
            if (index == Count - 1) pause();
            yield return this[index];
        }
    }
    IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
}
