using FinanceTracker.Infrastructure.Providers.Staking;

namespace FinanceTracker.Core.Tests;

public class StakingTests
{
    private static readonly Dictionary<string, decimal> Prices = new(StringComparer.OrdinalIgnoreCase) { ["ETH"] = 2000m, ["LSETH"] = 2100m };

    [Fact]
    public void Wrapped_token_is_converted_to_eth_at_its_rate()
    {
        var rates = new StakingRates(new Dictionary<string, decimal> { ["WSTETH"] = 1.25m });
        var h = rates.Holding("WSTETH", "Lido wrapped staked ETH", 2m, Prices);

        Assert.Equal("ETH", h.UnderlyingSymbol);
        Assert.Equal(2.5m, h.UnderlyingQuantity);
        Assert.Equal(5000m, h.Value);
        Assert.Equal(2500m, h.Price);
    }

    [Fact]
    public void Token_without_rate_falls_back_to_market_price()
    {
        var h = StakingRates.Empty.Holding("RETH", "Rocket Pool staked ETH", 1m, Prices);

        Assert.Null(h.UnderlyingQuantity);
        Assert.Null(h.Value); // no RETH market price either
    }

    [Theory]
    [InlineData("stETH", true)]
    [InlineData("CBETH", true)]
    [InlineData("ETH2", true)]
    [InlineData("CBWSETH", true)]
    [InlineData("ETH", false)]
    [InlineData("USDC", false)]
    public void Recognizes_staked_eth_symbols(string symbol, bool expected) =>
        Assert.Equal(expected, StakingRates.IsStakedEth(symbol));
}

public class AccountBalanceTests
{
    [Fact]
    public void Checking_with_pending_uses_available_balance()
    {
        var a = new Domain.Account { Name = "Checking", Type = Domain.AccountType.Checking, IncludePending = true, PostedBalance = 377m, AvailableBalance = 2555m };
        a.RecomputeBalance();
        Assert.Equal(2555m, a.Balance);

        a.IncludePending = false;
        a.RecomputeBalance();
        Assert.Equal(377m, a.Balance);
    }

    [Fact]
    public void Falls_back_to_posted_plus_pending_transactions()
    {
        var a = new Domain.Account { Name = "Savings", Type = Domain.AccountType.Savings, IncludePending = true, PostedBalance = 100m, PendingAmount = 50m };
        a.RecomputeBalance();
        Assert.Equal(150m, a.Balance);
    }

    [Fact]
    public void Credit_card_available_credit_is_never_used_as_balance()
    {
        var a = new Domain.Account { Name = "Card", Type = Domain.AccountType.CreditCard, IncludePending = true, PostedBalance = -377m, AvailableBalance = 2555m };
        a.RecomputeBalance();
        Assert.Equal(-377m, a.Balance);
    }
}
