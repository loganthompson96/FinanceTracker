namespace FinanceTracker.Core.Domain;

/// <summary>A financial account (bank, card, brokerage, wallet, ...) whose balance is tracked.</summary>
public sealed class Account
{
    public Guid Id { get; set; } = Guid.CreateVersion7();
    public required string Name { get; set; }
    public string? Institution { get; set; }
    public AccountType Type { get; set; }
    public AccountSource Source { get; set; }

    /// <summary>Provider-specific identifier, unique per source. Null for manual accounts.</summary>
    public string? ExternalId { get; set; }

    /// <summary>Only the last four characters are ever stored.</summary>
    public string? Mask { get; set; }

    public string Currency { get; set; } = "USD";

    /// <summary>
    /// Effective signed balance used everywhere in the app (debts are negative).
    /// For checking/savings with <see cref="IncludePending"/> this is the bank's available balance.
    /// </summary>
    public decimal Balance { get; set; }

    /// <summary>Posted (ledger) balance as reported by the bank: excludes pending activity.</summary>
    public decimal PostedBalance { get; set; }

    /// <summary>Bank-reported available balance: posted plus pending deposits minus pending charges/holds.</summary>
    public decimal? AvailableBalance { get; set; }

    /// <summary>Sum of pending transactions from the last sync (fallback when no available balance is reported).</summary>
    public decimal? PendingAmount { get; set; }

    /// <summary>Count pending deposits and charges in <see cref="Balance"/>. Applies to checking and savings.</summary>
    public bool IncludePending { get; set; }

    public static bool SupportsPending(AccountType type) => type is AccountType.Checking or AccountType.Savings;

    /// <summary>Recomputes <see cref="Balance"/> from the posted/available/pending figures.</summary>
    public void RecomputeBalance() =>
        Balance = IncludePending && SupportsPending(Type)
            ? AvailableBalance ?? PostedBalance + (PendingAmount ?? 0m)
            : PostedBalance;
    public DateTimeOffset? BalanceAsOf { get; set; }
    public bool IsHidden { get; set; }
    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;

    /// <summary>Credit cards: interest rate (APR %) from the statement, entered by the user. Banks don't report it.</summary>
    public decimal? Apr { get; set; }

    /// <summary>Credit cards: what the user plans to pay each month, for the payoff estimate.</summary>
    public decimal? PlannedPayment { get; set; }

    /// <summary>Credit cards: the part of the balance on a promotional rate (e.g. a 0% intro or balance transfer offer).</summary>
    public decimal? PromoBalance { get; set; }

    /// <summary>Credit cards: the promotional rate (APR %), usually 0.</summary>
    public decimal? PromoApr { get; set; }

    /// <summary>Credit cards: the last day of the promotional rate.</summary>
    public DateOnly? PromoEndsOn { get; set; }

    public List<Transaction> Transactions { get; set; } = [];
    public List<Holding> Holdings { get; set; } = [];
}

public sealed class Transaction
{
    public Guid Id { get; set; } = Guid.CreateVersion7();
    public Guid AccountId { get; set; }
    public Account? Account { get; set; }

    /// <summary>Provider transaction id (or a content hash for imports). Unique per account.</summary>
    public required string ExternalId { get; set; }

    public DateOnly Date { get; set; }

    /// <summary>Negative = money out, positive = money in.</summary>
    public decimal Amount { get; set; }

    public string Currency { get; set; } = "USD";
    public required string Description { get; set; }
    public string? Payee { get; set; }
    public string? Category { get; set; }
    public bool CategoryIsManual { get; set; }

    /// <summary>Category was chosen by Claude (via the MCP server). Claude may revise these, never the user's own.</summary>
    public bool CategorizedByClaude { get; set; }
    public bool Pending { get; set; }
    public DateTimeOffset ImportedAt { get; set; } = DateTimeOffset.UtcNow;
}

public sealed class Holding
{
    public Guid Id { get; set; } = Guid.CreateVersion7();
    public Guid AccountId { get; set; }
    public Account? Account { get; set; }
    public required string Symbol { get; set; }
    public string? Name { get; set; }
    public decimal Quantity { get; set; }
    public decimal? Price { get; set; }
    public decimal? Value { get; set; }
    public decimal? CostBasis { get; set; }

    /// <summary>For staking/liquid-staking tokens: the asset it represents (e.g. ETH) and how much.</summary>
    public string? UnderlyingSymbol { get; set; }

    public decimal? UnderlyingQuantity { get; set; }
    public DateTimeOffset AsOf { get; set; } = DateTimeOffset.UtcNow;
}

/// <summary>Daily balance per account, used for net worth history.</summary>
public sealed class BalanceSnapshot
{
    public Guid Id { get; set; } = Guid.CreateVersion7();
    public Guid AccountId { get; set; }
    public DateOnly Date { get; set; }
    public decimal Balance { get; set; }
}

public sealed class Loan
{
    public Guid Id { get; set; } = Guid.CreateVersion7();
    public required string Name { get; set; }
    public string? Lender { get; set; }
    public LoanKind Kind { get; set; }

    /// <summary>Principal still owed as of <see cref="BalanceAsOf"/>.</summary>
    public decimal CurrentBalance { get; set; }

    public DateOnly BalanceAsOf { get; set; }
    public decimal? OriginalAmount { get; set; }

    /// <summary>Annual percentage rate, e.g. 6.49 for 6.49%.</summary>
    public decimal Apr { get; set; }

    public decimal MonthlyPayment { get; set; }
    public decimal ExtraMonthlyPayment { get; set; }

    /// <summary>Day of month payment is due (1-31; clamped to month length).</summary>
    public int DueDay { get; set; }

    public string? Notes { get; set; }
    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;
}

/// <summary>A manually valued asset, e.g. vested company stock.</summary>
public sealed class ManualAsset
{
    public Guid Id { get; set; } = Guid.CreateVersion7();
    public required string Name { get; set; }
    public string Category { get; set; } = "Equity";
    public decimal Value { get; set; }
    public DateOnly AsOf { get; set; }
    public string? Notes { get; set; }
    public List<ManualAssetValue> History { get; set; } = [];
}

public sealed class ManualAssetValue
{
    public Guid Id { get; set; } = Guid.CreateVersion7();
    public Guid ManualAssetId { get; set; }
    public decimal Value { get; set; }
    public DateOnly AsOf { get; set; }
    public string? Note { get; set; }
}

/// <summary>An API secret, sealed with AES-256-GCM before it is persisted.</summary>
public sealed class Credential
{
    public Guid Id { get; set; } = Guid.CreateVersion7();
    public CredentialKind Kind { get; set; }
    public string? Label { get; set; }
    public required byte[] Ciphertext { get; set; }
    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;
    public DateTimeOffset? LastSyncAt { get; set; }
    public string? LastSyncError { get; set; }
}

public sealed class WalletAddress
{
    public Guid Id { get; set; } = Guid.CreateVersion7();
    public Chain Chain { get; set; }
    public required string Address { get; set; }
    public string? Label { get; set; }
    public DateTimeOffset? LastSyncAt { get; set; }
    public string? LastSyncError { get; set; }
}

public sealed class CategoryRule
{
    public Guid Id { get; set; } = Guid.CreateVersion7();

    /// <summary>Case-insensitive substring matched against payee/description.</summary>
    public required string Pattern { get; set; }

    public required string Category { get; set; }
    public int Priority { get; set; }
}

public sealed class AppSetting
{
    public required string Key { get; set; }
    public required string Value { get; set; }
}

/// <summary>Daily net worth totals, recorded after each sync.</summary>
public sealed class NetWorthSnapshot
{
    public Guid Id { get; set; } = Guid.CreateVersion7();
    public DateOnly Date { get; set; }
    public decimal Assets { get; set; }
    public decimal Liabilities { get; set; }
    public decimal NetWorth { get; set; }
}

/// <summary>
/// A crypto send out of an exchange account to an external address. The user is asked whether the
/// destination is their own wallet; if so, that address is tracked automatically.
/// </summary>
public sealed class TransferReview
{
    public Guid Id { get; set; } = Guid.CreateVersion7();
    public Guid TransactionId { get; set; }
    public Chain Chain { get; set; }
    public required string Address { get; set; }
    public decimal Amount { get; set; }
    public required string Symbol { get; set; }
    public decimal? UsdAmount { get; set; }
    public DateOnly Date { get; set; }
    public string? NetworkTxHash { get; set; }
    public TransferReviewStatus Status { get; set; }
    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;
    public DateTimeOffset? ResolvedAt { get; set; }
}

/// <summary>
/// One line of the monthly budget. Its actual amount comes from bank and card transactions in
/// <see cref="Category"/> and/or whose description or merchant contains <see cref="Match"/>.
/// </summary>
public sealed class BudgetItem
{
    public Guid Id { get; set; } = Guid.CreateVersion7();
    public required string Name { get; set; }
    public BudgetKind Kind { get; set; }

    /// <summary>Planned amount per month (positive, for income and expenses alike).</summary>
    public decimal Amount { get; set; }

    /// <summary>Lines with the same group (e.g. "Utilities") are shown and totalled together.</summary>
    public string? Group { get; set; }

    public string? Category { get; set; }
    public string? Match { get; set; }
    public BudgetDueRule DueRule { get; set; }
    public int? DueDay { get; set; }
    public string? Note { get; set; }
    public int SortOrder { get; set; }
}
