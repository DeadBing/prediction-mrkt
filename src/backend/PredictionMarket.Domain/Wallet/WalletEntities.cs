using PredictionMarket.Domain.Common;

namespace PredictionMarket.Domain.Wallet;

public sealed class WalletAccount
{
    public static readonly Guid TradingFeeRevenueId = Guid.Parse("df66000d-7404-4b4f-a000-000000000002");
    private WalletAccount() { }
    private WalletAccount(Guid id, Guid? ownerUserId, WalletAccountKind kind, string name, DateTimeOffset now)
    {
        Id = id; OwnerUserId = ownerUserId; Kind = kind; Name = name; CreatedAt = now; UpdatedAt = now;
    }

    public Guid Id { get; private set; }
    public Guid? OwnerUserId { get; private set; }
    public WalletAccountKind Kind { get; private set; }
    public string Name { get; private set; } = string.Empty;
    public long AvailableAtoms { get; private set; }
    public long ReservedAtoms { get; private set; }
    public DateTimeOffset CreatedAt { get; private set; }
    public DateTimeOffset UpdatedAt { get; private set; }

    public static WalletAccount CreateUser(Guid userId, DateTimeOffset now) => new(Guid.NewGuid(), userId, WalletAccountKind.User, "User wallet", now);
    public static WalletAccount CreateSystem(WalletAccountKind kind, string name, DateTimeOffset now)
    {
        if (kind == WalletAccountKind.User) throw new DomainException("Use CreateUser for user accounts.");
        return new(Guid.NewGuid(), null, kind, name.Trim(), now);
    }

    public static WalletAccount CreateTradingFeeRevenue() =>
        new(TradingFeeRevenueId, null, WalletAccountKind.TradingFeeRevenue, "Trading fee revenue", DateTimeOffset.UnixEpoch);

    public void Credit(long atoms, DateTimeOffset now)
    {
        RequirePositive(atoms); AvailableAtoms = checked(AvailableAtoms + atoms); UpdatedAt = now;
    }

    public void Debit(long atoms, DateTimeOffset now)
    {
        RequirePositive(atoms);
        if (AvailableAtoms < atoms) throw new DomainException("Insufficient available VUSD balance.");
        AvailableAtoms -= atoms; UpdatedAt = now;
    }

    public void Reserve(long atoms, DateTimeOffset now)
    {
        Debit(atoms, now); ReservedAtoms = checked(ReservedAtoms + atoms); UpdatedAt = now;
    }

    public void Release(long atoms, DateTimeOffset now)
    {
        RequirePositive(atoms);
        if (ReservedAtoms < atoms) throw new DomainException("Reserved balance is insufficient.");
        ReservedAtoms -= atoms; AvailableAtoms = checked(AvailableAtoms + atoms); UpdatedAt = now;
    }

    public void ConsumeReserved(long atoms, DateTimeOffset now)
    {
        RequirePositive(atoms);
        if (ReservedAtoms < atoms) throw new DomainException("Reserved balance is insufficient.");
        ReservedAtoms -= atoms; UpdatedAt = now;
    }

    private static void RequirePositive(long atoms) { if (atoms <= 0) throw new DomainException("Amount must be positive."); }
}

public sealed class LedgerJournal
{
    private readonly List<LedgerEntry> _entries = [];
    private LedgerJournal() { }
    private LedgerJournal(LedgerJournalType type, string reference, string idempotencyKey, DateTimeOffset now)
    {
        Id = Guid.NewGuid(); Type = type; Reference = reference; IdempotencyKey = idempotencyKey; CreatedAt = now;
    }

    public Guid Id { get; private set; }
    public LedgerJournalType Type { get; private set; }
    public string Reference { get; private set; } = string.Empty;
    public string IdempotencyKey { get; private set; } = string.Empty;
    public DateTimeOffset CreatedAt { get; private set; }
    public IReadOnlyCollection<LedgerEntry> Entries => _entries;

    public static LedgerJournal Create(LedgerJournalType type, string reference, string idempotencyKey, DateTimeOffset now) =>
        new(type, reference, idempotencyKey, now);

    public LedgerJournal Add(Guid accountId, LedgerBucket bucket, long amountAtoms)
    {
        if (amountAtoms == 0) throw new DomainException("Ledger entries cannot be zero.");
        _entries.Add(LedgerEntry.Create(Id, accountId, bucket, amountAtoms));
        return this;
    }

    public void EnsureBalanced()
    {
        if (_entries.Count < 2 || _entries.Sum(x => (decimal)x.AmountAtoms) != 0) throw new DomainException("Ledger journal is not balanced.");
    }
}

public sealed class LedgerEntry
{
    private LedgerEntry() { }
    private LedgerEntry(Guid journalId, Guid accountId, LedgerBucket bucket, long amountAtoms)
    { Id = Guid.NewGuid(); JournalId = journalId; AccountId = accountId; Bucket = bucket; AmountAtoms = amountAtoms; }

    public Guid Id { get; private set; }
    public Guid JournalId { get; private set; }
    public Guid AccountId { get; private set; }
    public LedgerBucket Bucket { get; private set; }
    public long AmountAtoms { get; private set; }
    internal static LedgerEntry Create(Guid journalId, Guid accountId, LedgerBucket bucket, long amountAtoms) => new(journalId, accountId, bucket, amountAtoms);
}
