using FinanceTracker.Core.Domain;

namespace FinanceTracker.Core.Tests;

public sealed class BitcoinHoldingsTests
{
    private static readonly DateOnly Today = new(2025, 9, 3);

    private static Holding Hold(string symbol, decimal quantity, decimal? value = null) => new() { Symbol = symbol, Quantity = quantity, Value = value };

    [Fact]
    public void Btc_per_share_matches_fidelitys_published_figures()
    {
        Assert.Equal(0.00087327m, Math.Round(BitcoinHoldings.BtcPerFbtcShare(new DateOnly(2025, 2, 19)), 8));
        Assert.InRange(BitcoinHoldings.BtcPerFbtcShare(Today), 0.00087205m, 0.00087215m);
    }

    [Theory]
    [InlineData("FBTC", AccountType.Brokerage, true)]
    [InlineData("fbtc", AccountType.Retirement, true)]
    [InlineData("FIDELITY WISE ORIGIN BITCOIN FUND", AccountType.Brokerage, true)]
    [InlineData("FBTC", AccountType.CryptoWallet, false)]
    [InlineData("VOO", AccountType.Brokerage, false)]
    public void Recognizes_fbtc(string symbol, AccountType type, bool expected) =>
        Assert.Equal(expected, BitcoinHoldings.IsFbtc(type, Hold(symbol, 1m)));

    [Fact]
    public void Btc_amount_covers_btc_wrapped_btc_and_fbtc()
    {
        Assert.Equal(0.5m, BitcoinHoldings.BtcAmount(AccountType.CryptoExchange, Hold("BTC", 0.5m), Today));
        Assert.Equal(0.2m, BitcoinHoldings.BtcAmount(AccountType.CryptoWallet, Hold("CBBTC", 0.2m), Today));
        Assert.InRange(BitcoinHoldings.BtcAmount(AccountType.Brokerage, Hold("FBTC", 1000m), Today)!.Value, 0.872m, 0.8722m);
        Assert.Null(BitcoinHoldings.BtcAmount(AccountType.CryptoExchange, Hold("ETH", 1m), Today));
    }

    [Fact]
    public void Fbtc_value_never_exceeds_the_balance()
    {
        var account = new Account { Name = "Brokerage", ExternalId = "x", Type = AccountType.Brokerage, Balance = 900m };
        account.Holdings.Add(Hold("FBTC", 10m, 1_000m));
        account.Holdings.Add(Hold("VOO", 1m, 500m));
        Assert.Equal(900m, BitcoinHoldings.FbtcValue(account));
        account.Balance = 1_500m;
        Assert.Equal(1_000m, BitcoinHoldings.FbtcValue(account));
    }
}
