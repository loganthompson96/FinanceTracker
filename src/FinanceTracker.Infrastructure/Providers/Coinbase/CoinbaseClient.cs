using System.Globalization;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using FinanceTracker.Core.Domain;
using FinanceTracker.Core.Providers;
using FinanceTracker.Infrastructure.Providers.Chains;
using FinanceTracker.Infrastructure.Providers.Pricing;

namespace FinanceTracker.Infrastructure.Providers.Coinbase;

/// <summary>Coinbase App API (v2) key, as downloaded from the CDP portal (ECDSA, view-only).</summary>
public sealed record CoinbaseApiKey(string Name, string PrivateKey)
{
    public static CoinbaseApiKey Parse(string json)
    {
        try
        {
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;
            var name = (root.TryGetProperty("name", out var n) ? n : root.GetProperty("id")).GetString();
            var key = root.GetProperty("privateKey").GetString();
            if (string.IsNullOrWhiteSpace(name) || string.IsNullOrWhiteSpace(key))
            {
                throw new ProviderException("The key file must contain \"name\" and \"privateKey\".");
            }

            if (!key.Contains("BEGIN EC PRIVATE KEY", StringComparison.Ordinal) && !key.Contains("BEGIN PRIVATE KEY", StringComparison.Ordinal))
            {
                throw new ProviderException("Coinbase App API needs an ECDSA key. Create the key with the ECDSA signature algorithm.");
            }

            return new CoinbaseApiKey(name, key);
        }
        catch (JsonException ex)
        {
            throw new ProviderException("Paste the full JSON key file downloaded from the Coinbase Developer Platform.", ex);
        }
        catch (KeyNotFoundException ex)
        {
            throw new ProviderException("The key file must contain \"name\" and \"privateKey\".", ex);
        }
    }
}

public sealed class CoinbaseClient(HttpClient http, IPriceService prices, Staking.StakingRateService staking, TimeProvider time)
{
    public const string HttpClientName = "coinbase";
    private const string Host = "api.coinbase.com";
    private const int MaxTransactionsPerAccount = 100;

    public async Task<ProviderResult> FetchAsync(CoinbaseApiKey key, CancellationToken ct)
    {
        using var ecdsa = ECDsa.Create();
        try
        {
            ecdsa.ImportFromPem(key.PrivateKey.Replace("\\n", "\n", StringComparison.Ordinal));
        }
        catch (ArgumentException ex)
        {
            throw new ProviderException("The Coinbase private key could not be read.", ex);
        }

        var cbAccounts = new List<JsonElement>();
        string? path = "/v2/accounts?limit=100";
        while (path is not null)
        {
            using var page = await GetAsync(ecdsa, key.Name, path, ct);
            foreach (var a in page.RootElement.GetProperty("data").EnumerateArray())
            {
                cbAccounts.Add(a.Clone());
            }

            path = page.RootElement.TryGetProperty("pagination", out var p) && p.TryGetProperty("next_uri", out var next)
                   && next.ValueKind == JsonValueKind.String && !string.IsNullOrEmpty(next.GetString())
                ? next.GetString()
                : null;
        }

        var usd = await prices.GetUsdPricesAsync(ct);
        var stakingRates = await staking.GetAsync(usd, ct);
        var holdings = new List<ProviderHolding>();
        var transactions = new List<ProviderTransaction>();
        var warnings = new List<string>();

        foreach (var a in cbAccounts)
        {
            var balance = a.GetProperty("balance");
            var amount = ParseDecimal(balance.GetProperty("amount").GetString());
            var currency = balance.GetProperty("currency").GetString() ?? "?";

            // BTC history is always read in full (even at a zero balance) so sends to the user's
            // wallet can be found; other currencies only matter while they hold a balance.
            var fullHistory = string.Equals(currency, "BTC", StringComparison.OrdinalIgnoreCase);
            if (amount == 0m && !fullHistory)
            {
                continue;
            }

            await FetchTransactionsAsync(a.GetProperty("id").GetString()!, currency, fullHistory ? 20 : 1);
            if (amount == 0m)
            {
                continue;
            }

            decimal? price = usd.TryGetValue(currency, out var px) ? px : null;
            var name = a.TryGetProperty("currency", out var c) && c.ValueKind == JsonValueKind.Object && c.TryGetProperty("name", out var cn)
                ? cn.GetString()
                : currency;
            if (Staking.StakingRates.IsStakedEth(currency))
            {
                var staked = stakingRates.Holding(currency, name ?? currency, amount, usd);
                holdings.Add(staked);
                price = staked.Price;
            }
            else
            {
                holdings.Add(new ProviderHolding(currency, name, amount, price, price is { } pr ? Math.Round(amount * pr, 2) : null, null));
            }

            if (price is null)
            {
                warnings.Add($"No USD price for {currency}; it is excluded from totals.");
            }
        }

        async Task FetchTransactionsAsync(string accountId, string currency, int maxPages)
        {
            string? next = $"/v2/accounts/{Uri.EscapeDataString(accountId)}/transactions?limit={MaxTransactionsPerAccount}";
            try
            {
                for (var page = 0; page < maxPages && next is not null; page++)
                {
                    using var txDoc = await GetAsync(ecdsa, key.Name, next, ct);
                    foreach (var t in txDoc.RootElement.GetProperty("data").EnumerateArray())
                    {
                        transactions.Add(MapTransaction(t, currency));
                    }

                    next = txDoc.RootElement.TryGetProperty("pagination", out var p) && p.TryGetProperty("next_uri", out var nu)
                           && nu.ValueKind == JsonValueKind.String && !string.IsNullOrEmpty(nu.GetString())
                        ? nu.GetString()
                        : null;
                }
            }
            catch (ProviderException ex)
            {
                warnings.Add($"{currency} transactions: {ex.Message}");
            }
        }

        var total = holdings.Sum(h => h.Value ?? 0m);
        var account = new ProviderAccount(
            ExternalId: "coinbase",
            Name: "Coinbase",
            Institution: "Coinbase",
            Type: AccountType.CryptoExchange,
            Currency: "USD",
            Balance: total,
            AvailableBalance: null,
            BalanceAsOf: time.GetUtcNow(),
            Mask: null,
            Transactions: transactions,
            Holdings: holdings);
        return new ProviderResult(AccountSource.Coinbase, [account], warnings);
    }

    private static ProviderTransaction MapTransaction(JsonElement t, string currency)
    {
        var native = t.TryGetProperty("native_amount", out var na) ? na : t.GetProperty("amount");
        var amount = ParseDecimal(native.GetProperty("amount").GetString());
        var cryptoAmount = ParseDecimal(t.GetProperty("amount").GetProperty("amount").GetString());
        var type = t.TryGetProperty("type", out var ty) ? ty.GetString() : "transaction";
        var title = t.TryGetProperty("details", out var d) && d.TryGetProperty("title", out var dt) ? dt.GetString() : null;
        var created = t.TryGetProperty("created_at", out var ca) && DateTimeOffset.TryParse(ca.GetString(), CultureInfo.InvariantCulture, out var when)
            ? when
            : DateTimeOffset.UtcNow;
        var status = t.TryGetProperty("status", out var st) ? st.GetString() : null;
        var transfer = type == "send" && cryptoAmount < 0m ? ExtractTransfer(t, currency, -cryptoAmount) : null;
        return new ProviderTransaction(
            ExternalId: t.GetProperty("id").GetString()!,
            Date: DateOnly.FromDateTime(created.LocalDateTime),
            Amount: amount,
            Currency: "USD",
            Description: $"{title ?? type} · {cryptoAmount.ToString("0.########", CultureInfo.InvariantCulture)} {currency}",
            Payee: transfer is null ? "Coinbase" : ChainMath.ShortAddress(transfer.Address),
            Pending: status is "pending",
            Transfer: transfer);
    }

    /// <summary>
    /// For a send to an on-chain address, works out which supported chain and address it went to.
    /// Sends to emails/Coinbase users, or on chains the app doesn't track, return null.
    /// </summary>
    internal static ProviderTransfer? ExtractTransfer(JsonElement t, string currency, decimal amount)
    {
        if (!t.TryGetProperty("to", out var to) || to.ValueKind != JsonValueKind.Object)
        {
            return null;
        }

        var address = to.TryGetProperty("address", out var a) && a.ValueKind == JsonValueKind.String ? a.GetString()
            : to.TryGetProperty("address_info", out var ai) && ai.ValueKind == JsonValueKind.Object
              && ai.TryGetProperty("address", out var a2) ? a2.GetString()
            : null;
        if (string.IsNullOrWhiteSpace(address))
        {
            return null;
        }

        address = address.Trim();
        var networkText = t.TryGetProperty("network", out var n) ? n.GetRawText().ToUpperInvariant() : string.Empty;
        Chain? chain = currency.ToUpperInvariant() switch
        {
            "BTC" => Chain.Bitcoin,
            "DOGE" => Chain.Dogecoin,
            "SOL" => Chain.Solana,
            _ when address.StartsWith("0x", StringComparison.OrdinalIgnoreCase) =>
                networkText.Contains("\"BASE", StringComparison.Ordinal) || networkText.Contains("BASE\"", StringComparison.Ordinal)
                    ? Chain.Base
                    : Chain.Ethereum,
            _ when AddressValidator.IsValid(Chain.Solana, address) && networkText.Contains("SOLANA", StringComparison.Ordinal) => Chain.Solana,
            _ => null,
        };
        if (chain is not { } c || !AddressValidator.IsValid(c, address))
        {
            return null;
        }

        var hash = t.TryGetProperty("network", out var net) && net.ValueKind == JsonValueKind.Object
                   && net.TryGetProperty("hash", out var h) && h.ValueKind == JsonValueKind.String ? h.GetString() : null;
        return new ProviderTransfer(c, address, amount, currency.ToUpperInvariant(), hash);
    }

    private async Task<JsonDocument> GetAsync(ECDsa key, string keyName, string pathAndQuery, CancellationToken ct)
    {
        var path = pathAndQuery.Split('?', 2)[0];
        using var request = new HttpRequestMessage(HttpMethod.Get, $"https://{Host}{pathAndQuery}");
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", BuildJwt(key, keyName, $"GET {Host}{path}"));
        using var response = await http.SendAsync(request, ct);
        if (response.StatusCode == System.Net.HttpStatusCode.Unauthorized)
        {
            throw new ProviderException("Coinbase rejected the API key. Check that it is an ECDSA key with View permission.");
        }

        if (!response.IsSuccessStatusCode)
        {
            throw new ProviderException($"Coinbase request failed ({(int)response.StatusCode}).");
        }

        await using var stream = await response.Content.ReadAsStreamAsync(ct);
        return await JsonDocument.ParseAsync(stream, cancellationToken: ct);
    }

    /// <summary>Builds a short-lived ES256 JWT per the CDP API key authentication spec.</summary>
    internal string BuildJwt(ECDsa key, string keyName, string uri)
    {
        var now = time.GetUtcNow().ToUnixTimeSeconds();
        var header = JsonSerializer.SerializeToUtf8Bytes(new Dictionary<string, object>
        {
            ["alg"] = "ES256",
            ["typ"] = "JWT",
            ["kid"] = keyName,
            ["nonce"] = Convert.ToHexString(RandomNumberGenerator.GetBytes(16)).ToLowerInvariant(),
        });
        var payload = JsonSerializer.SerializeToUtf8Bytes(new Dictionary<string, object>
        {
            ["sub"] = keyName,
            ["iss"] = "cdp",
            ["nbf"] = now,
            ["exp"] = now + 120,
            ["uri"] = uri,
        });
        var signingInput = $"{Base64Url(header)}.{Base64Url(payload)}";
        var signature = key.SignData(Encoding.ASCII.GetBytes(signingInput), HashAlgorithmName.SHA256, DSASignatureFormat.IeeeP1363FixedFieldConcatenation);
        return $"{signingInput}.{Base64Url(signature)}";
    }

    private static string Base64Url(byte[] bytes) => Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');

    private static decimal ParseDecimal(string? s) =>
        decimal.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out var d) ? d : 0m;
}
