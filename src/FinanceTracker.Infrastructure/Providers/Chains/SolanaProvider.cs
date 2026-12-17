using System.Globalization;
using System.Text.Json;
using FinanceTracker.Core.Domain;
using FinanceTracker.Core.Providers;

namespace FinanceTracker.Infrastructure.Providers.Chains;

/// <summary>Solana via public JSON-RPC: SOL balance, SPL token balances and recent SOL movements.</summary>
public sealed class SolanaProvider(HttpClient http) : IChainProvider
{
    public const string HttpClientName = "solana";
    private const decimal LamportsPerSol = 1_000_000_000m;
    private const int RecentTransactionCount = 15;
    private static readonly Uri Rpc = new("https://api.mainnet-beta.solana.com");

    private static readonly string[] TokenPrograms =
    [
        "TokenkegQfeZyiNwAJbNbGKPFXCWuBvf9Ss623VQ5DA",
        "TokenzQdBNbLqP5VEhdkAS6EPFLC1PHnBqCXEpPxuEb",
    ];

    /// <summary>Well-known mints; anything else is listed but not valued (protects against spam tokens).</summary>
    private static readonly Dictionary<string, string> KnownMints = new()
    {
        ["EPjFWdd5AufqSSqeM2qN1xzybapC8G4wEGGkZwyTDt1v"] = "USDC",
        ["Es9vMFrzaCERmJfrF4H2FYD4KCoNkY11McCe8BenwNYB"] = "USDT",
        ["JUPyiwrYJFskUPiHa7hkeR8VUtAeFoSYbKedZNsDvCN"] = "JUP",
        ["DezXAZ8z7PnrnRJjz3wXBoRgixCa6xjnB7YaB1pPB263"] = "BONK",
        ["So11111111111111111111111111111111111111112"] = "WSOL",
    };

    public IReadOnlyCollection<Chain> Chains { get; } = [Chain.Solana];

    public async Task<(ProviderAccount Account, IReadOnlyList<string> Warnings)> FetchAsync(ChainFetchContext context, CancellationToken ct)
    {
        var address = context.Wallet.Address;
        var warnings = new List<string>();

        decimal sol;
        using (var bal = await ChainMath.RpcAsync(http, Rpc, "getBalance", [address], ct))
        {
            sol = bal.RootElement.GetProperty("result").GetProperty("value").GetInt64() / LamportsPerSol;
        }

        var tokens = new List<ProviderHolding>();
        foreach (var program in TokenPrograms)
        {
            using var doc = await ChainMath.RpcAsync(http, Rpc, "getTokenAccountsByOwner",
                [address, new { programId = program }, new { encoding = "jsonParsed" }], ct);
            foreach (var acct in doc.RootElement.GetProperty("result").GetProperty("value").EnumerateArray())
            {
                var info = acct.GetProperty("account").GetProperty("data").GetProperty("parsed").GetProperty("info");
                var mint = info.GetProperty("mint").GetString()!;
                var amountText = info.GetProperty("tokenAmount").GetProperty("uiAmountString").GetString();
                if (!decimal.TryParse(amountText, NumberStyles.Float, CultureInfo.InvariantCulture, out var qty) || qty == 0m)
                {
                    continue;
                }

                if (KnownMints.TryGetValue(mint, out var symbol))
                {
                    decimal? price = context.UsdPrices.TryGetValue(symbol, out var p) ? p : null;
                    tokens.Add(new ProviderHolding(symbol, null, qty, price, ChainMath.Value(qty, symbol, context.UsdPrices), null));
                }
                else
                {
                    tokens.Add(new ProviderHolding(ChainMath.ShortAddress(mint), "Unverified token", qty, null, null, null));
                }
            }
        }

        var transactions = new List<ProviderTransaction>();
        try
        {
            using var sigs = await ChainMath.RpcAsync(http, Rpc, "getSignaturesForAddress", [address, new { limit = RecentTransactionCount }], ct);
            foreach (var s in sigs.RootElement.GetProperty("result").EnumerateArray())
            {
                var signature = s.GetProperty("signature").GetString()!;
                using var txDoc = await ChainMath.RpcAsync(http, Rpc, "getTransaction",
                    [signature, new { encoding = "jsonParsed", maxSupportedTransactionVersion = 0 }], ct);
                var tx = txDoc.RootElement.GetProperty("result");
                if (tx.ValueKind != JsonValueKind.Object)
                {
                    continue;
                }

                var keys = tx.GetProperty("transaction").GetProperty("message").GetProperty("accountKeys").EnumerateArray()
                    .Select(k => k.ValueKind == JsonValueKind.Object ? k.GetProperty("pubkey").GetString() : k.GetString()).ToList();
                var index = keys.IndexOf(address);
                if (index < 0)
                {
                    continue;
                }

                var meta = tx.GetProperty("meta");
                var delta = (meta.GetProperty("postBalances")[index].GetInt64() - meta.GetProperty("preBalances")[index].GetInt64()) / LamportsPerSol;
                if (delta == 0m)
                {
                    continue; // token-only transfer; SPL deltas are reflected in balances
                }

                var when = tx.TryGetProperty("blockTime", out var bt) && bt.ValueKind == JsonValueKind.Number
                    ? DateTimeOffset.FromUnixTimeSeconds(bt.GetInt64())
                    : DateTimeOffset.UtcNow;
                transactions.Add(new ProviderTransaction(signature, DateOnly.FromDateTime(when.LocalDateTime), delta, "SOL",
                    delta > 0 ? "Received SOL" : "Sent SOL", null, false));
            }
        }
        catch (ProviderException ex)
        {
            warnings.Add($"Solana history: {ex.Message}");
        }

        return (WalletAccount.Build(context, "SOL", "Solana", sol, transactions, tokens), warnings);
    }
}
