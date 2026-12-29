using FinanceTracker.Core.Domain;

namespace FinanceTracker.Core;

/// <summary>
/// Works out how much bitcoin a holding represents. Shares of FBTC (Fidelity Wise Origin Bitcoin Fund) in a
/// brokerage or retirement account count as the bitcoin behind them, and their value counts as crypto.
/// </summary>
public static class BitcoinHoldings
{
    public const string Symbol = "BTC";

    // Fidelity's 2025 WHFIT statement lists the bitcoin behind each share daily: 0.00087327 on this date, and
    // 0.00087210 on 2025-09-03. It only shrinks, by the fund's 0.25% yearly fee. Using it rather than the ratio of
    // the two prices keeps the amount steady while the stock market is closed and bitcoin still trades.
    private const double BtcPerShareAtReference = 0.00087327;
    private const double YearlyFee = 0.0025;
    private static readonly DateOnly Reference = new(2025, 2, 19);

    public static decimal BtcPerFbtcShare(DateOnly date) =>
        (decimal)(BtcPerShareAtReference * Math.Exp(-YearlyFee * (date.DayNumber - Reference.DayNumber) / 365d));

    /// <summary>Only in brokerage and retirement accounts: a crypto token elsewhere could share the ticker.</summary>
    public static bool IsFbtc(AccountType account, Holding holding) =>
        account is AccountType.Brokerage or AccountType.Retirement
        && (string.Equals(holding.Symbol, "FBTC", StringComparison.OrdinalIgnoreCase)
            // SimpleFIN sometimes leaves the ticker out, and then the symbol is the fund's name.
            || holding.Symbol.Contains("WISE ORIGIN BITCOIN", StringComparison.OrdinalIgnoreCase));

    /// <summary>The bitcoin a holding represents, or null if it isn't bitcoin.</summary>
    public static decimal? BtcAmount(AccountType account, Holding holding, DateOnly today) =>
        IsFbtc(account, holding) ? Math.Round(holding.Quantity * BtcPerFbtcShare(today), 8)
        : account is AccountType.CryptoExchange or AccountType.CryptoWallet && holding.Symbol.ToUpperInvariant() is Symbol or "WBTC" or "CBBTC" ? holding.Quantity
        : null;

    /// <summary>The part of an account's balance that is FBTC, never more than the balance itself (e.g. on margin).</summary>
    public static decimal FbtcValue(Account account) =>
        Math.Min(account.Holdings.Where(h => IsFbtc(account.Type, h)).Sum(h => h.Value ?? 0m), Math.Max(account.Balance, 0m));
}
