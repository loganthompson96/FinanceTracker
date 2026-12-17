using FinanceTracker.Core.Domain;

namespace FinanceTracker.Core.Providers;

public sealed record ProviderAccount(
    string ExternalId,
    string Name,
    string? Institution,
    AccountType Type,
    string Currency,
    decimal Balance,
    decimal? AvailableBalance,
    DateTimeOffset BalanceAsOf,
    string? Mask,
    IReadOnlyList<ProviderTransaction> Transactions,
    IReadOnlyList<ProviderHolding> Holdings);

public sealed record ProviderTransaction(
    string ExternalId,
    DateOnly Date,
    decimal Amount,
    string Currency,
    string Description,
    string? Payee,
    bool Pending,
    ProviderTransfer? Transfer = null);

/// <summary>An outgoing crypto send to an external address (e.g. from Coinbase to a self-custody wallet).</summary>
public sealed record ProviderTransfer(Chain Chain, string Address, decimal Amount, string Symbol, string? NetworkTxHash);

public sealed record ProviderHolding(
    string Symbol,
    string? Name,
    decimal Quantity,
    decimal? Price,
    decimal? Value,
    decimal? CostBasis,
    string? UnderlyingSymbol = null,
    decimal? UnderlyingQuantity = null);

public sealed record ProviderResult(
    AccountSource Source,
    IReadOnlyList<ProviderAccount> Accounts,
    IReadOnlyList<string> Warnings);
