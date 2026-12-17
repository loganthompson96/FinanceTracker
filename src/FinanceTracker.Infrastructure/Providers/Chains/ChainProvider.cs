using System.Globalization;
using System.Numerics;
using System.Text.Json;
using System.Text.RegularExpressions;
using FinanceTracker.Core.Domain;
using FinanceTracker.Core.Providers;

namespace FinanceTracker.Infrastructure.Providers.Chains;

public sealed record ChainFetchContext(
    WalletAddress Wallet,
    IReadOnlyDictionary<string, decimal> UsdPrices,
    string? EtherscanApiKey,
    Staking.StakingRates Staking);

/// <summary>Reads a public wallet address. Never needs (or accepts) private keys.</summary>
public interface IChainProvider
{
    IReadOnlyCollection<Chain> Chains { get; }
    Task<(ProviderAccount Account, IReadOnlyList<string> Warnings)> FetchAsync(ChainFetchContext context, CancellationToken ct);
}

public static partial class AddressValidator
{
    public static bool IsValid(Chain chain, string address) => chain switch
    {
        Chain.Ethereum or Chain.Base => EvmRegex().IsMatch(address),
        Chain.Bitcoin => BtcBech32Regex().IsMatch(address) || BtcBase58Regex().IsMatch(address),
        Chain.Dogecoin => DogeRegex().IsMatch(address),
        Chain.Solana => SolRegex().IsMatch(address),
        _ => false,
    };

    [GeneratedRegex("^0x[0-9a-fA-F]{40}$")] private static partial Regex EvmRegex();
    [GeneratedRegex("^(bc1)[02-9ac-hj-np-z]{8,87}$")] private static partial Regex BtcBech32Regex();
    [GeneratedRegex("^[13][1-9A-HJ-NP-Za-km-z]{25,34}$")] private static partial Regex BtcBase58Regex();
    [GeneratedRegex("^[DA9][1-9A-HJ-NP-Za-km-z]{25,34}$")] private static partial Regex DogeRegex();
    [GeneratedRegex("^[1-9A-HJ-NP-Za-km-z]{32,44}$")] private static partial Regex SolRegex();
}

internal static class ChainMath
{
    public static decimal FromBaseUnits(BigInteger value, int decimals)
    {
        // decimal holds ~28 digits; scale down via BigInteger first to avoid overflow on huge balances.
        var divisor = BigInteger.Pow(10, decimals);
        var whole = BigInteger.DivRem(value, divisor, out var remainder);
        return (decimal)whole + ((decimal)remainder / (decimal)divisor);
    }

    public static BigInteger ParseHex(string? hex)
    {
        if (string.IsNullOrEmpty(hex) || hex == "0x")
        {
            return BigInteger.Zero;
        }

        var digits = hex.StartsWith("0x", StringComparison.OrdinalIgnoreCase) ? hex[2..] : hex;
        return BigInteger.Parse("0" + digits, NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture);
    }

    public static decimal? Value(decimal quantity, string symbol, IReadOnlyDictionary<string, decimal> prices) =>
        prices.TryGetValue(symbol, out var p) ? Math.Round(quantity * p, 2) : null;

    public static string ShortAddress(string address) => address.Length > 12 ? $"{address[..6]}…{address[^4..]}" : address;

    public static async Task<JsonDocument> RpcAsync(HttpClient http, Uri endpoint, string method, object[] parameters, CancellationToken ct)
    {
        var body = JsonSerializer.Serialize(new { jsonrpc = "2.0", id = 1, method, @params = parameters });
        using var content = new StringContent(body, System.Text.Encoding.UTF8, "application/json");
        using var response = await http.PostAsync(endpoint, content, ct);
        if (!response.IsSuccessStatusCode)
        {
            throw new ProviderException($"{endpoint.Host} returned {(int)response.StatusCode} for {method}.");
        }

        await using var stream = await response.Content.ReadAsStreamAsync(ct);
        var doc = await JsonDocument.ParseAsync(stream, cancellationToken: ct);
        if (doc.RootElement.TryGetProperty("error", out var error))
        {
            var message = error.TryGetProperty("message", out var m) ? m.GetString() : "unknown error";
            doc.Dispose();
            throw new ProviderException($"{endpoint.Host} {method} failed: {message}");
        }

        return doc;
    }
}
