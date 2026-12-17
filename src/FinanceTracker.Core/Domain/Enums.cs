namespace FinanceTracker.Core.Domain;

public enum AccountType
{
    Checking,
    Savings,
    CreditCard,
    Brokerage,
    Retirement,
    CryptoExchange,
    CryptoWallet,
    Loan,
    Equity,
    Other,
}

public enum AccountSource
{
    SimpleFin,
    Coinbase,
    OnChain,
    Manual,
    Import,
}

public enum LoanKind
{
    Auto,
    Student,
    Other,
}

public enum Chain
{
    Ethereum,
    Base,
    Bitcoin,
    Solana,
    Dogecoin,
}

public enum TransferReviewStatus
{
    Pending,
    Mine,
    NotMine,
}

public enum CredentialKind
{
    SimpleFinAccessUrl,
    CoinbaseApiKey,
    EtherscanApiKey,

    /// <summary>No longer used (the Ask page now runs on the user's Claude subscription); kept so old rows still load.</summary>
    AnthropicApiKey,
}

public enum BudgetKind
{
    Income,
    Expense,
}

/// <summary>When a budget line is due each month.</summary>
public enum BudgetDueRule
{
    /// <summary>No set date (gas, groceries, ...).</summary>
    None,

    /// <summary>On <see cref="BudgetItem.DueDay"/> (the month's last day when the month is shorter).</summary>
    DayOfMonth,

    EndOfMonth,

    /// <summary>The day after the month's first payday.</summary>
    DayAfterPayday,
}
