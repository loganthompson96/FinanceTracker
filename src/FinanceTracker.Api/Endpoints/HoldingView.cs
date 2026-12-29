using FinanceTracker.Core;
using FinanceTracker.Core.Domain;

namespace FinanceTracker.Api.Endpoints;

/// <summary>A holding as the API returns it. FBTC shares get bitcoin as their underlying asset.</summary>
public sealed record HoldingView(
    string Symbol, string? Name, decimal Quantity, decimal? Price, decimal? Value, decimal? CostBasis, string? UnderlyingSymbol, decimal? UnderlyingQuantity)
{
    public static List<HoldingView> ListFor(Account account, DateOnly today) =>
        account.Holdings.OrderByDescending(h => h.Value ?? 0m).Select(h =>
        {
            var fbtc = BitcoinHoldings.IsFbtc(account.Type, h);
            return new HoldingView(h.Symbol, h.Name, h.Quantity, h.Price, h.Value, h.CostBasis,
                fbtc ? BitcoinHoldings.Symbol : h.UnderlyingSymbol,
                fbtc ? BitcoinHoldings.BtcAmount(account.Type, h, today) : h.UnderlyingQuantity);
        }).ToList();
}
