using FinanceTracker.Core;
using FinanceTracker.Core.Domain;
using FinanceTracker.Core.Providers;

namespace FinanceTracker.Infrastructure.Providers.SimpleFin;

/// <summary>
/// Robinhood's crypto account comes through SimpleFIN, often as only a dollar balance. The owner holds bitcoin
/// there, so a balance without positions is recorded as a BTC holding: the balance divided by bitcoin's price.
/// </summary>
public static class RobinhoodCrypto
{
    public static bool Matches(string? name, string? institution)
    {
        var text = $"{name} {institution}";
        return text.Contains("ROBINHOOD", StringComparison.OrdinalIgnoreCase) && text.Contains("CRYPTO", StringComparison.OrdinalIgnoreCase);
    }

    public static ProviderAccount WithBitcoin(ProviderAccount account, decimal? btcPrice)
    {
        if (account.Type != AccountType.CryptoExchange || !Matches(account.Name, account.Institution))
        {
            return account;
        }

        if (account.Holdings.Count > 0)
        {
            return account with { Holdings = account.Holdings.Select(h => IsBitcoin(h) ? Normalize(h, btcPrice) : h).ToList() };
        }

        return account.Balance > 0m && btcPrice is > 0m
            ? account with { Holdings = [new ProviderHolding(BitcoinHoldings.Symbol, "Bitcoin", Math.Round(account.Balance / btcPrice.Value, 8), btcPrice, account.Balance, null)] }
            : account;
    }

    // The symbol may be a pair (BTC-USD), or the description when SimpleFIN has no symbol.
    private static bool IsBitcoin(ProviderHolding h) =>
        h.Symbol.ToUpperInvariant() is "BTC" or "BTC-USD" or "BTC/USD" or "BTCUSD" or "BITCOIN";

    private static ProviderHolding Normalize(ProviderHolding h, decimal? btcPrice) =>
        h.Quantity == 0m && h.Value is > 0m && btcPrice is > 0m
            ? h with { Symbol = BitcoinHoldings.Symbol, Quantity = Math.Round(h.Value.Value / btcPrice.Value, 8), Price = btcPrice }
            : h with { Symbol = BitcoinHoldings.Symbol };
}
