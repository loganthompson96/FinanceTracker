using System.Globalization;
using System.Numerics;
using System.Text.Json;
using FinanceTracker.Core.Domain;
using FinanceTracker.Core.Providers;

namespace FinanceTracker.Infrastructure.Providers.Chains;

/// <summary>
/// Ethereum and Base. Balances come from public JSON-RPC (no key). Only well-known token contracts are
/// queried, which also keeps airdropped scam tokens out of your totals. Transaction history uses the
/// Etherscan V2 multichain API when an API key is configured.
/// </summary>
public sealed class EvmProvider(HttpClient http) : IChainProvider
{
    public const string HttpClientName = "evm";

    private sealed record Token(string Symbol, string Contract, int Decimals, string? Name = null);

    private sealed record Network(int ChainId, string NativeSymbol, Uri Rpc, Token[] Tokens);

    private static readonly Dictionary<Chain, Network> Networks = new()
    {
        [Chain.Ethereum] = new(1, "ETH", new Uri("https://ethereum-rpc.publicnode.com"),
        [
            new("USDC", "0xA0b86991c6218b36c1d19D4a2e9Eb0cE3606eB48", 6),
            new("USDT", "0xdAC17F958D2ee523a2206206994597C13D831ec7", 6),
            new("DAI", "0x6B175474E89094C44Da98b954EedeAC495271d0F", 18),
            new("WETH", "0xC02aaA39b223FE8D0A0e5C4F27eAD9083C756Cc2", 18),
            new("WBTC", "0x2260FAC5E5542a773Aa44fBCfeDf7C193bc2C599", 8),
            new("CBBTC", "0xcbB7C0000aB88B473b1f5aFd9ef808440eed33Bf", 8),
            new("LINK", "0x514910771AF9Ca656af840dff83E8264EcF986CA", 18),
            new("UNI", "0x1f9840a85d5aF5bf1D1762F925BDADdC4201F984", 18),
            new("SHIB", "0x95aD61b0a150d79219dCF64E1E6Cc01f0B64C4cE", 18),
            new("PEPE", "0x6982508145454Ce325dDbE47a25d4ec3d2311933", 18),
            // Liquid staking tokens: what you hold after staking ETH from a self-custody wallet.
            new("STETH", "0xae7ab96520DE3A18E5e111B5EaAb095312D7fE84", 18, "Lido staked ETH"),
            new("WSTETH", "0x7f39C581F595B53c5cb19bD0b3f8dA6c935E2Ca0", 18, "Lido wrapped staked ETH"),
            new("CBETH", "0xBe9895146f7AF43049ca1c1AE358B0541Ea49704", 18, "Coinbase staked ETH"),
            new("RETH", "0xae78736Cd615f374D3085123A210448E74Fc6393", 18, "Rocket Pool staked ETH"),
            new("LSETH", "0x8c1BEd5b9a0928467c9B1341Da1D7BD5e10b6549", 18, "Liquid Collective staked ETH"),
            new("CBWSETH", "0x30a4aa1d14d44f0f5bfe887447ab6facc94a549f", 18, "Coinbase Wallet staked ETH"),
        ]),
        [Chain.Base] = new(8453, "ETH", new Uri("https://mainnet.base.org"),
        [
            new("USDC", "0x833589fCD6eDb6E08f4c7C32D4f71b54bdA02913", 6),
            new("WETH", "0x4200000000000000000000000000000000000006", 18),
            new("CBBTC", "0xcbB7C0000aB88B473b1f5aFd9ef808440eed33Bf", 8),
            new("CBETH", "0x2Ae3F1Ec7F1F5012CFEab0185bfc7aa3cf0DEc22", 18, "Coinbase staked ETH"),
            new("WSTETH", "0xc1CBa3fCea344f92D9239c08C0568f6F2F0ee452", 18, "Lido wrapped staked ETH"),
            new("RETH", "0xB6fe221Fe9EeF5aBa221c348bA20A1Bf5e73624c", 18, "Rocket Pool staked ETH"),
            new("DAI", "0x50c5725949A6F0c72E6C4a641F24049A917DB0Cb", 18),
        ]),
    };

    public IReadOnlyCollection<Chain> Chains { get; } = [Chain.Ethereum, Chain.Base];

    public async Task<(ProviderAccount Account, IReadOnlyList<string> Warnings)> FetchAsync(ChainFetchContext context, CancellationToken ct)
    {
        var network = Networks[context.Wallet.Chain];
        var address = context.Wallet.Address;
        var warnings = new List<string>();
        var holdings = new List<ProviderHolding>();

        using (var balanceDoc = await ChainMath.RpcAsync(http, network.Rpc, "eth_getBalance", [address, "latest"], ct))
        {
            var eth = ChainMath.FromBaseUnits(ChainMath.ParseHex(balanceDoc.RootElement.GetProperty("result").GetString()), 18);
            if (eth > 0m)
            {
                holdings.Add(new ProviderHolding(network.NativeSymbol, "Ether", eth, Price(network.NativeSymbol), ChainMath.Value(eth, network.NativeSymbol, context.UsdPrices), null));
            }
        }

        foreach (var token in network.Tokens)
        {
            // balanceOf(address) selector 0x70a08231 + 32-byte left-padded address
            var data = "0x70a08231" + address[2..].ToLowerInvariant().PadLeft(64, '0');
            using var doc = await ChainMath.RpcAsync(http, network.Rpc, "eth_call", [new { to = token.Contract, data }, "latest"], ct);
            var qty = ChainMath.FromBaseUnits(ChainMath.ParseHex(doc.RootElement.GetProperty("result").GetString()), token.Decimals);
            if (qty <= 0m)
            {
                continue;
            }

            holdings.Add(Staking.StakingRates.IsStakedEth(token.Symbol)
                ? context.Staking.Holding(token.Symbol, token.Name ?? token.Symbol, qty, context.UsdPrices)
                : new ProviderHolding(token.Symbol, token.Name, qty, Price(token.Symbol), ChainMath.Value(qty, token.Symbol, context.UsdPrices), null));
        }

        var transactions = new List<ProviderTransaction>();
        if (!string.IsNullOrEmpty(context.EtherscanApiKey))
        {
            try
            {
                transactions.AddRange(await FetchTransactionsAsync(network, address, context.EtherscanApiKey, ct));
            }
            catch (ProviderException ex)
            {
                warnings.Add(ex.Message);
            }
        }

        var account = new ProviderAccount(
            ExternalId: $"{context.Wallet.Chain}:{address.ToLowerInvariant()}",
            Name: context.Wallet.Label ?? $"{context.Wallet.Chain} {ChainMath.ShortAddress(address)}",
            Institution: "Coinbase Wallet",
            Type: AccountType.CryptoWallet,
            Currency: "USD",
            Balance: holdings.Sum(h => h.Value ?? 0m),
            AvailableBalance: null,
            BalanceAsOf: DateTimeOffset.UtcNow,
            Mask: address[^4..],
            Transactions: transactions,
            Holdings: holdings);
        return (account, warnings);

        decimal? Price(string symbol) => context.UsdPrices.TryGetValue(symbol, out var p) ? p : null;
    }

    private async Task<List<ProviderTransaction>> FetchTransactionsAsync(Network network, string address, string apiKey, CancellationToken ct)
    {
        var url = new Uri($"https://api.etherscan.io/v2/api?chainid={network.ChainId}&module=account&action=txlist" +
                          $"&address={address}&page=1&offset=50&sort=desc&apikey={Uri.EscapeDataString(apiKey)}");
        using var response = await http.GetAsync(url, ct);
        if (!response.IsSuccessStatusCode)
        {
            throw new ProviderException($"Etherscan returned {(int)response.StatusCode}.");
        }

        await using var stream = await response.Content.ReadAsStreamAsync(ct);
        using var doc = await JsonDocument.ParseAsync(stream, cancellationToken: ct);
        var result = doc.RootElement.GetProperty("result");
        if (result.ValueKind != JsonValueKind.Array)
        {
            var message = result.GetString() ?? "unknown";
            if (message.Contains("No transactions", StringComparison.OrdinalIgnoreCase))
            {
                return [];
            }

            // Etherscan echoes request details in some errors; only surface the generic status message.
            throw new ProviderException($"Etherscan ({network.ChainId}): {doc.RootElement.GetProperty("message").GetString()}");
        }

        var list = new List<ProviderTransaction>();
        foreach (var tx in result.EnumerateArray())
        {
            var from = tx.GetProperty("from").GetString() ?? "";
            var to = tx.GetProperty("to").GetString() ?? "";
            var value = ChainMath.FromBaseUnits(BigInteger.Parse(tx.GetProperty("value").GetString() ?? "0", CultureInfo.InvariantCulture), 18);
            var outgoing = from.Equals(address, StringComparison.OrdinalIgnoreCase);
            var fee = outgoing
                ? ChainMath.FromBaseUnits(
                    BigInteger.Parse(tx.GetProperty("gasUsed").GetString() ?? "0", CultureInfo.InvariantCulture)
                    * BigInteger.Parse(tx.GetProperty("gasPrice").GetString() ?? "0", CultureInfo.InvariantCulture), 18)
                : 0m;
            var failed = tx.TryGetProperty("isError", out var e) && e.GetString() == "1";
            var amount = failed ? -fee : outgoing ? -(value + fee) : value;
            var timestamp = DateTimeOffset.FromUnixTimeSeconds(long.Parse(tx.GetProperty("timeStamp").GetString() ?? "0", CultureInfo.InvariantCulture));
            list.Add(new ProviderTransaction(
                ExternalId: tx.GetProperty("hash").GetString()!,
                Date: DateOnly.FromDateTime(timestamp.LocalDateTime),
                Amount: amount,
                Currency: network.NativeSymbol,
                Description: (outgoing ? $"Sent to {ChainMath.ShortAddress(to)}" : $"Received from {ChainMath.ShortAddress(from)}") + (failed ? " (failed)" : ""),
                Payee: outgoing ? to : from,
                Pending: false));
        }

        return list;
    }
}
