using FinanceTracker.Core.Providers;
using FinanceTracker.Infrastructure.Providers.Chains;
using Microsoft.Extensions.Logging;

namespace FinanceTracker.Infrastructure.Providers.Staking;

/// <summary>How much ETH one unit of each liquid-staking token is worth.</summary>
public sealed record StakingRates(IReadOnlyDictionary<string, decimal> EthPerToken)
{
    public static readonly StakingRates Empty = new(new Dictionary<string, decimal>());

    public static bool IsStakedEth(string symbol) => StakingRateService.StakedEthSymbols.Contains(symbol);

    /// <summary>
    /// Builds a holding for a staked-ETH token: records the ETH it represents and values it
    /// at that amount of ETH (more reliable than thin token markets).
    /// </summary>
    public ProviderHolding Holding(string symbol, string name, decimal quantity, IReadOnlyDictionary<string, decimal> usdPrices)
    {
        if (!EthPerToken.TryGetValue(symbol, out var rate))
        {
            decimal? px = usdPrices.TryGetValue(symbol, out var p) ? p : null;
            return new ProviderHolding(symbol, name, quantity, px, px is { } v ? Math.Round(quantity * v, 2) : null, null);
        }

        var eth = quantity * rate;
        decimal? ethPrice = usdPrices.TryGetValue("ETH", out var e) ? e : null;
        var value = ethPrice is { } ep ? Math.Round(eth * ep, 2) : (decimal?)null;
        var price = ethPrice is { } ep2 ? Math.Round(rate * ep2, 6) : (decimal?)null;
        return new ProviderHolding(symbol, name, quantity, price, value, null, "ETH", Math.Round(eth, 12));
    }
}

/// <summary>
/// Reads live exchange rates from the token contracts on Ethereum mainnet (keyless public RPC), cached for an hour.
/// stETH and Coinbase's ETH2 are 1:1 with ETH; LsETH falls back to the ratio of Coinbase prices.
/// </summary>
public sealed class StakingRateService(IHttpClientFactory httpFactory, TimeProvider time, ILogger<StakingRateService> logger) : IDisposable
{
    public static readonly HashSet<string> StakedEthSymbols = new(StringComparer.OrdinalIgnoreCase)
    {
        "STETH", "WSTETH", "CBETH", "RETH", "LSETH", "ETH2", "CBWSETH",
    };

    private static readonly Uri Rpc = new("https://ethereum-rpc.publicnode.com");

    // (symbol, contract, selector of the zero-arg "ETH per token" view function)
    private static readonly (string Symbol, string Contract, string Selector)[] RateCalls =
    [
        ("WSTETH", "0x7f39C581F595B53c5cb19bD0b3f8dA6c935E2Ca0", "0x035faf82"), // stEthPerToken()
        ("CBETH", "0xBe9895146f7AF43049ca1c1AE358B0541Ea49704", "0x3ba0b9a9"),  // exchangeRate()
        ("RETH", "0xae78736Cd615f374D3085123A210448E74Fc6393", "0xe6aa216c"),   // getExchangeRate()
    ];

    // Kiln-style pool shares: ETH per share = totalUnderlyingSupply() / totalSupply().
    // cbwsETH is the non-transferable share token behind Coinbase Wallet's built-in "Staked balance".
    private static readonly (string Symbol, string Contract)[] PoolShareTokens =
    [
        ("CBWSETH", "0x30a4aa1d14d44f0f5bfe887447ab6facc94a549f"),
    ];

    private readonly SemaphoreSlim _gate = new(1, 1);
    private Dictionary<string, decimal> _onChain = [];
    private DateTimeOffset _fetchedAt = DateTimeOffset.MinValue;

    public async Task<StakingRates> GetAsync(IReadOnlyDictionary<string, decimal> usdPrices, CancellationToken ct)
    {
        await _gate.WaitAsync(ct);
        try
        {
            if (time.GetUtcNow() - _fetchedAt > TimeSpan.FromHours(1))
            {
                var http = httpFactory.CreateClient(EvmProvider.HttpClientName);
                var fresh = new Dictionary<string, decimal>(StringComparer.OrdinalIgnoreCase);
                foreach (var (symbol, contract, selector) in RateCalls)
                {
                    try
                    {
                        using var doc = await ChainMath.RpcAsync(http, Rpc, "eth_call", [new { to = contract, data = selector }, "latest"], ct);
                        var rate = ChainMath.FromBaseUnits(ChainMath.ParseHex(doc.RootElement.GetProperty("result").GetString()), 18);
                        if (rate is > 0.5m and < 5m) // sanity bounds: these only ever drift slowly above 1
                        {
                            fresh[symbol] = rate;
                        }
                    }
                    catch (Exception ex) when (ProviderErrors.IsRecoverable(ex))
                    {
                        logger.LogWarning("Could not read {Symbol} staking rate: {Error}", symbol, ex.GetType().Name);
                    }
                }

                foreach (var (symbol, contract) in PoolShareTokens)
                {
                    try
                    {
                        var underlying = await CallUintAsync(http, contract, "0x143a08d4", ct); // totalUnderlyingSupply()
                        var shares = await CallUintAsync(http, contract, "0x18160ddd", ct);     // totalSupply()
                        if (shares > 0m && underlying / shares is var rate and > 0.5m and < 5m)
                        {
                            fresh[symbol] = Math.Round(rate, 18);
                        }
                    }
                    catch (Exception ex) when (ProviderErrors.IsRecoverable(ex))
                    {
                        logger.LogWarning("Could not read {Symbol} staking rate: {Error}", symbol, ex.GetType().Name);
                    }
                }

                if (fresh.Count > 0)
                {
                    _onChain = fresh;
                    _fetchedAt = time.GetUtcNow();
                }
            }

            var rates = new Dictionary<string, decimal>(_onChain, StringComparer.OrdinalIgnoreCase)
            {
                ["STETH"] = 1m,
                ["ETH2"] = 1m,
            };

            // Anything without an on-chain rate: use the market price ratio if both prices exist.
            if (usdPrices.TryGetValue("ETH", out var eth) && eth > 0m)
            {
                foreach (var symbol in StakedEthSymbols)
                {
                    if (!rates.ContainsKey(symbol) && usdPrices.TryGetValue(symbol, out var px) && px > 0m)
                    {
                        rates[symbol] = Math.Round(px / eth, 8);
                    }
                }
            }

            return new StakingRates(rates);
        }
        finally
        {
            _gate.Release();
        }
    }

    private static async Task<decimal> CallUintAsync(HttpClient http, string contract, string selector, CancellationToken ct)
    {
        using var doc = await ChainMath.RpcAsync(http, Rpc, "eth_call", [new { to = contract, data = selector }, "latest"], ct);
        return ChainMath.FromBaseUnits(ChainMath.ParseHex(doc.RootElement.GetProperty("result").GetString()), 18);
    }

    public void Dispose() => _gate.Dispose();
}
