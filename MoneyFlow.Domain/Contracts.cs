namespace MoneyFlow.Domain;

public enum AccountKind
{
    Wallet, HomeCash, Current, Savings, FixedDeposit, PiggyBank, CoinJar, MoneyBox, Envelope,
    Emergency, Locker, DailySavings, CustomContainer, Digital, BusinessCash, CreditCard, Investment,
    ForeignCurrency, InTransit, Other, Receivable, Loan, Payable, Gold, Vehicle, Property, Equipment,
    OtherAsset, OtherLiability
}
public enum Kind
{
    Opening, Income, Expense, Transfer, BankDeposit, AtmWithdrawal, SavingsDeposit, SavingsWithdrawal,
    LoanGiven, LoanReceived, PrincipalReceived, PrincipalPaid, InterestIncome, InterestExpense, Refund,
    Reimbursement, Advance, ServiceCharge, Adjustment, CardPurchase, CardSettlement, OwnerCapital,
    OwnerWithdrawal, Split, Pending, Completion, Reversal, Exchange, Valuation
}
public record Profile(long Id, string Name, bool Business = false)
{
    public override string ToString() => Name;
}
public record Account(string Name, AccountKind Kind, long ProfileId, string Currency = "LKR",
    long Id = 0, long Balance = 0, DateTime Created = default, bool Restricted = false,
    bool Sealed = false, bool Archived = false, bool Closed = false, long Target = 0, DateTime? TargetDate = null,
    string Color = "#147B67", string Icon = "", string Notes = "", string Bank = "", string Number = "",
    string Purpose = "", string Location = "", DateTime? VerifiedAt = null, long? Verified = null)
{
    public bool Physical => Kind is >= AccountKind.PiggyBank and <= AccountKind.CustomContainer;
    public bool Liability => Kind is AccountKind.CreditCard or AccountKind.Loan or AccountKind.Payable or AccountKind.OtherLiability;
    public bool Liquid => !Liability && Kind is not (AccountKind.FixedDeposit or AccountKind.Investment or AccountKind.InTransit or AccountKind.Receivable or AccountKind.Gold or AccountKind.Vehicle or AccountKind.Property or AccountKind.Equipment or AccountKind.OtherAsset);
    public bool Spendable => Liquid && !Restricted && !Sealed && !Archived && !Closed;
    public override string ToString() => $"{Name} · {Currency}";
}
public record Allocation(long AccountId, long Amount);
public record CategoryPart(string Category, long Amount);
public record Posting(Kind Kind, long AccountId, long Amount, DateTime Date, long? OtherId = null,
    long Fee = 0, string Category = "", string Description = "", string Reference = "", string Notes = "",
    string Party = "", string Tags = "", string Method = "", string Attachment = "", long? OriginalId = null,
    decimal Rate = 0, long? Received = null, IReadOnlyList<Allocation>? Payments = null,
    IReadOnlyList<CategoryPart>? Categories = null, string? Key = null, string Plan = "", string Status = "Cleared",
    IReadOnlyList<CountItem>? Denominations = null)
{
    // Only a file explicitly selected in this session may be embedded.
    // Never dereference a path from an existing record or restored backup.
    [System.Text.Json.Serialization.JsonIgnore]
    public Receipt? NewReceipt { get; init; }
}
public record Entry(long? AccountId, long Amount, string Currency, string Bucket, string Category, long ProfileId);
public record Journal(long Id, Posting Data, IReadOnlyList<Entry> Entries, bool Reversed = false, bool Completed = false);
public record CountItem(long Value, int Quantity, bool Coin);
public record CashCount(long Id, long AccountId, long Expected, long Actual, DateTime Date, string Notes, long? AdjustmentId, IReadOnlyList<CountItem> Items, bool OpenedContainer=false);
public record Reconciliation(long AccountId, long Expected, long Actual, DateTime Date, string Notes = "",
    bool Approve = false, bool Open = false, bool Close = false, IReadOnlyList<Allocation>? Distribute = null,
    IReadOnlyList<CountItem>? Items = null, string? Key = null);

/// <summary>Debits are positive including on liability accounts. Account.Balance is signed net worth.
/// Postings use positive magnitudes except Opening, Adjustment, Valuation (signed change).
/// AccountId is cash side for loan, repayment, advance and settlement, OtherId the debt/receivable.
/// For transfers AccountId is source. Expense and Income entries use buckets "Expense" and "Income".
/// All date bounds inclusive. No IDs generated outside the database.</summary>
public interface ILedger
{
    IReadOnlyList<Profile> Profiles();
    long CreateProfile(string name, bool business);
    long CreateAccount(Account account, long opening = 0);
    void UpdateAccount(Account account);
    IReadOnlyList<Account> Accounts(DateTime? asOf = null);
    long Post(Posting posting);
    long Correct(long journalId, Posting replacement, string reason);
    IReadOnlyList<long> PostBatch(IReadOnlyList<Posting> batch);
    long Reverse(long journalId, DateTime date, string reason, string? key = null);
    long Complete(long journalId, DateTime date, string? key = null);
    IReadOnlyList<Journal> History(DateTime? from = null, DateTime? to = null);
    long Reconcile(Reconciliation request);
    IReadOnlyList<CashCount> Counts(long accountId);
    string Get(string key, string fallback = "");
    void Set(string key, string value);
    void Verify();
}
