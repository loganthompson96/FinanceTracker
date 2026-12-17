using System.Text.Json;
using FinanceTracker.Core.Domain;
using FinanceTracker.Core.Providers;

namespace FinanceTracker.Infrastructure.Providers.Chains;

/// <summary>Bitcoin via the public mempool.space Esplora API.</summary>
public sealed class BitcoinProvider(HttpClient http) : IChainProvider
{
    public const string HttpClientName = "bitcoin";
    private const decimal SatsPerBtc = 100_000_000m;

    public IReadOnlyCollection<Chain> Chains { get; } = [Chain.Bitcoin];

    public async Task<(ProviderAccount Account, IReadOnlyList<string> Warnings)> FetchAsync(ChainFetchContext context, CancellationToken ct)
    {
        var address = context.Wallet.Address;
        using var info = await GetJsonAsync($"https://mempool.space/api/address/{address}", ct);
        long Sum(string stats) =>
            info.RootElement.GetProperty(stats).GetProperty("funded_txo_sum").GetInt64()
            - info.RootElement.GetProperty(stats).GetProperty("spent_txo_sum").GetInt64();
        var btc = (Sum("chain_stats") + Sum("mempool_stats")) / SatsPerBtc;

        var transactions = new List<ProviderTransaction>();
        using var txs = await GetJsonAsync($"https://mempool.space/api/address/{address}/txs", ct);
        foreach (var tx in txs.RootElement.EnumerateArray())
        {
            long delta = 0;
            foreach (var vout in tx.GetProperty("vout").EnumerateArray())
            {
                if (vout.TryGetProperty("scriptpubkey_address", out var a) && a.GetString() == address)
                {
                    delta += vout.GetProperty("value").GetInt64();
                }
            }

            foreach (var vin in tx.GetProperty("vin").EnumerateArray())
            {
                if (vin.TryGetProperty("prevout", out var prev) && prev.ValueKind == JsonValueKind.Object
                    && prev.TryGetProperty("scriptpubkey_address", out var a) && a.GetString() == address)
                {
                    delta -= prev.GetProperty("value").GetInt64();
                }
            }

            var status = tx.GetProperty("status");
            var confirmed = status.GetProperty("confirmed").GetBoolean();
            var when = confirmed && status.TryGetProperty("block_time", out var bt)
                ? DateTimeOffset.FromUnixTimeSeconds(bt.GetInt64())
                : DateTimeOffset.UtcNow;
            transactions.Add(new ProviderTransaction(
                tx.GetProperty("txid").GetString()!,
                DateOnly.FromDateTime(when.LocalDateTime),
                delta / SatsPerBtc,
                "BTC",
                delta >= 0 ? "Received BTC" : "Sent BTC",
                null,
                !confirmed));
        }

        return (WalletAccount.Build(context, "BTC", "Bitcoin", btc, transactions), []);
    }

    private async Task<JsonDocument> GetJsonAsync(string url, CancellationToken ct)
    {
        using var response = await http.GetAsync(new Uri(url), ct);
        if (!response.IsSuccessStatusCode)
        {
            throw new ProviderException($"mempool.space returned {(int)response.StatusCode}.");
        }

        await using var stream = await response.Content.ReadAsStreamAsync(ct);
        return await JsonDocument.ParseAsync(stream, cancellationToken: ct);
    }
}

/// <summary>Dogecoin via the public BlockCypher API (keyless tier: ~100 requests/hour).</summary>
public sealed class DogecoinProvider(HttpClient http) : IChainProvider
{
    public const string HttpClientName = "dogecoin";
    private const decimal KoinuPerDoge = 100_000_000m;

    public IReadOnlyCollection<Chain> Chains { get; } = [Chain.Dogecoin];

    public async Task<(ProviderAccount Account, IReadOnlyList<string> Warnings)> FetchAsync(ChainFetchContext context, CancellationToken ct)
    {
        var address = context.Wallet.Address;
        using var response = await http.GetAsync(new Uri($"https://api.blockcypher.com/v1/doge/main/addrs/{address}?limit=50"), ct);
        if (!response.IsSuccessStatusCode)
        {
            throw new ProviderException($"BlockCypher returned {(int)response.StatusCode}.");
        }

        await using var stream = await response.Content.ReadAsStreamAsync(ct);
        using var doc = await JsonDocument.ParseAsync(stream, cancellationToken: ct);
        var root = doc.RootElement;
        var doge = root.GetProperty("final_balance").GetInt64() / KoinuPerDoge;

        var byTx = new Dictionary<string, (long Delta, DateTimeOffset When, bool Pending)>();
        foreach (var (property, pending) in new[] { ("txrefs", false), ("unconfirmed_txrefs", true) })
        {
            if (!root.TryGetProperty(property, out var refs))
            {
                continue;
            }

            foreach (var r in refs.EnumerateArray())
            {
                var hash = r.GetProperty("tx_hash").GetString()!;
                var value = r.GetProperty("value").GetInt64();
                var isInput = r.GetProperty("tx_input_n").GetInt32() >= 0;
                var when = r.TryGetProperty("confirmed", out var c) && c.TryGetDateTimeOffset(out var t) ? t
                    : r.TryGetProperty("received", out var rc) && rc.TryGetDateTimeOffset(out var t2) ? t2
                    : DateTimeOffset.UtcNow;
                byTx.TryGetValue(hash, out var current);
                byTx[hash] = (current.Delta + (isInput ? -value : value), when, pending);
            }
        }

        var transactions = byTx.Select(kv => new ProviderTransaction(
            kv.Key,
            DateOnly.FromDateTime(kv.Value.When.LocalDateTime),
            kv.Value.Delta / KoinuPerDoge,
            "DOGE",
            kv.Value.Delta >= 0 ? "Received DOGE" : "Sent DOGE",
            null,
            kv.Value.Pending)).ToList();

        return (WalletAccount.Build(context, "DOGE", "Dogecoin", doge, transactions), []);
    }
}

internal static class WalletAccount
{
    public static ProviderAccount Build(ChainFetchContext context, string symbol, string name, decimal quantity,
        IReadOnlyList<ProviderTransaction> transactions, IEnumerable<ProviderHolding>? extraHoldings = null)
    {
        var holdings = new List<ProviderHolding>();
        if (quantity > 0m)
        {
            decimal? price = context.UsdPrices.TryGetValue(symbol, out var p) ? p : null;
            holdings.Add(new ProviderHolding(symbol, name, quantity, price, ChainMath.Value(quantity, symbol, context.UsdPrices), null));
        }

        holdings.AddRange(extraHoldings ?? []);
        var address = context.Wallet.Address;
        return new ProviderAccount(
            ExternalId: $"{context.Wallet.Chain}:{address}",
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
    }
}
