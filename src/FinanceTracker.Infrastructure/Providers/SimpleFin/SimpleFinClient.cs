using System.Globalization;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using FinanceTracker.Core.Domain;
using FinanceTracker.Core.Providers;

namespace FinanceTracker.Infrastructure.Providers.SimpleFin;

/// <summary>
/// SimpleFIN Bridge protocol client (https://www.simplefin.org/protocol.html).
/// A one-time setup token is exchanged for an access URL that embeds Basic-auth credentials;
/// that access URL is the secret and is stored encrypted.
/// </summary>
public sealed class SimpleFinClient(HttpClient http)
{
    public const string HttpClientName = "simplefin";

    /// <summary>Claims a setup token and returns the access URL.</summary>
    public async Task<string> ClaimSetupTokenAsync(string setupToken, CancellationToken ct)
    {
        string claimUrl;
        try
        {
            claimUrl = Encoding.UTF8.GetString(Convert.FromBase64String(setupToken.Trim()));
        }
        catch (FormatException ex)
        {
            throw new ProviderException("That doesn't look like a SimpleFIN setup token.", ex);
        }

        if (!Uri.TryCreate(claimUrl, UriKind.Absolute, out var claimUri) || claimUri.Scheme != Uri.UriSchemeHttps)
        {
            throw new ProviderException("The setup token must decode to an https URL.");
        }

        using var request = new HttpRequestMessage(HttpMethod.Post, claimUri) { Content = new ByteArrayContent([]) };
        using var response = await http.SendAsync(request, ct);
        if (!response.IsSuccessStatusCode)
        {
            throw new ProviderException(response.StatusCode == System.Net.HttpStatusCode.Forbidden
                ? "This setup token was already claimed or is invalid. Create a new one in SimpleFIN Bridge."
                : $"SimpleFIN claim failed ({(int)response.StatusCode}).");
        }

        var accessUrl = (await response.Content.ReadAsStringAsync(ct)).Trim();
        if (!Uri.TryCreate(accessUrl, UriKind.Absolute, out var accessUri) || accessUri.Scheme != Uri.UriSchemeHttps
            || string.IsNullOrEmpty(accessUri.UserInfo))
        {
            throw new ProviderException("SimpleFIN returned an unexpected access URL.");
        }

        return accessUrl;
    }

    public async Task<ProviderResult> FetchAsync(string accessUrl, DateTimeOffset startDate, CancellationToken ct)
    {
        var access = new Uri(accessUrl);
        var userInfo = Uri.UnescapeDataString(access.UserInfo);
        var baseUrl = new UriBuilder(access) { UserName = string.Empty, Password = string.Empty }.Uri.ToString().TrimEnd('/');
        var url = $"{baseUrl}/accounts?pending=1&start-date={startDate.ToUnixTimeSeconds()}";

        using var request = new HttpRequestMessage(HttpMethod.Get, url);
        request.Headers.Authorization = new AuthenticationHeaderValue("Basic", Convert.ToBase64String(Encoding.UTF8.GetBytes(userInfo)));
        using var response = await http.SendAsync(request, ct);
        if (response.StatusCode is System.Net.HttpStatusCode.Forbidden or System.Net.HttpStatusCode.Unauthorized)
        {
            throw new ProviderException("SimpleFIN rejected the stored access credentials. Reconnect SimpleFIN in Settings.");
        }

        if (response.StatusCode == System.Net.HttpStatusCode.PaymentRequired)
        {
            throw new ProviderException("SimpleFIN subscription payment is required.");
        }

        if (!response.IsSuccessStatusCode)
        {
            throw new ProviderException($"SimpleFIN request failed ({(int)response.StatusCode}).");
        }

        await using var stream = await response.Content.ReadAsStreamAsync(ct);
        using var doc = await JsonDocument.ParseAsync(stream, cancellationToken: ct);
        return Map(Parse(doc.RootElement));
    }

    /// <summary>
    /// Reads the response leniently: numbers may arrive as JSON numbers or strings, and an account that
    /// still can't be read is skipped with a warning instead of failing the whole sync.
    /// </summary>
    internal static AccountSet Parse(JsonElement root)
    {
        if (root.ValueKind != JsonValueKind.Object)
        {
            throw new ProviderException("SimpleFIN returned an unexpected response.");
        }

        var set = new AccountSet
        {
            Errors = root.TryGetProperty("errors", out var e) && e.ValueKind == JsonValueKind.Array
                ? e.EnumerateArray().Select(x => x.ValueKind == JsonValueKind.String ? x.GetString()! : x.GetRawText()).ToList()
                : null,
            ErrList = TryDeserialize<List<ErrorItem>>(root, "errlist"),
            Connections = TryDeserialize<List<Connection>>(root, "connections"),
            Accounts = [],
            SkippedAccounts = [],
        };

        if (root.TryGetProperty("accounts", out var accounts) && accounts.ValueKind == JsonValueKind.Array)
        {
            foreach (var element in accounts.EnumerateArray())
            {
                try
                {
                    set.Accounts.Add(element.Deserialize<SfAccount>(Lenient) ?? throw new JsonException("empty account"));
                }
                catch (JsonException)
                {
                    var name = element.ValueKind == JsonValueKind.Object && element.TryGetProperty("name", out var n) && n.ValueKind == JsonValueKind.String
                        ? n.GetString()
                        : "an account";
                    set.SkippedAccounts.Add($"Couldn't read {name} from SimpleFIN; it was skipped.");
                }
            }
        }

        return set;
    }

    private static T? TryDeserialize<T>(JsonElement root, string property) where T : class
    {
        if (!root.TryGetProperty(property, out var value) || value.ValueKind != JsonValueKind.Array)
        {
            return null;
        }

        try
        {
            return value.Deserialize<T>(Lenient);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static readonly JsonSerializerOptions Lenient = new()
    {
        NumberHandling = JsonNumberHandling.AllowReadingFromString,
        Converters = { new FlexibleStringConverter() },
    };

    /// <summary>Accepts a JSON string, number or boolean for string fields (SimpleFIN sends numbers as strings, some bridges don't).</summary>
    internal sealed class FlexibleStringConverter : JsonConverter<string>
    {
        public override string? Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options) => reader.TokenType switch
        {
            JsonTokenType.String => reader.GetString(),
            JsonTokenType.Number => Encoding.UTF8.GetString(reader.HasValueSequence ? System.Buffers.BuffersExtensions.ToArray(reader.ValueSequence) : reader.ValueSpan),
            JsonTokenType.True => "true",
            JsonTokenType.False => "false",
            JsonTokenType.Null => null,
            _ => throw new JsonException($"Unexpected {reader.TokenType} for a text field."),
        };

        public override void Write(Utf8JsonWriter writer, string value, JsonSerializerOptions options) => writer.WriteStringValue(value);
    }

    internal static ProviderResult Map(AccountSet payload)
    {
        var warnings = new List<string>();
        warnings.AddRange(payload.SkippedAccounts ?? []);
        warnings.AddRange(payload.Errors ?? []);
        if (payload.ErrList is not null)
        {
            warnings.AddRange(payload.ErrList.Select(e => e.Message ?? e.Code ?? "Unknown error"));
        }

        var orgNames = (payload.Connections ?? []).Where(c => c.ConnId is not null)
            .ToDictionary(c => c.ConnId!, c => c.Name ?? c.OrgId);

        var accounts = new List<ProviderAccount>();
        foreach (var a in payload.Accounts ?? [])
        {
            var institution = a.Org?.Name ?? a.Org?.Domain ?? (a.ConnId is not null && orgNames.TryGetValue(a.ConnId, out var n) ? n : null);
            var holdings = (a.Holdings ?? []).Select(h =>
            {
                var shares = ParseDecimal(h.Shares) ?? 0m;
                var value = ParseDecimal(h.MarketValue);
                return new ProviderHolding(
                    Symbol: string.IsNullOrWhiteSpace(h.Symbol) ? (h.Description ?? "UNKNOWN") : h.Symbol,
                    Name: h.Description,
                    Quantity: shares,
                    Price: shares > 0m && value is { } v ? Math.Round(v / shares, 6) : null,
                    Value: value,
                    CostBasis: ParseDecimal(h.CostBasis));
            }).ToList();

            var balance = ParseDecimal(a.Balance) ?? 0m;
            var transactions = (a.Transactions ?? []).Select(t => new ProviderTransaction(
                ExternalId: t.Id ?? $"{t.Posted}-{t.Amount}-{t.Description}",
                Date: DateOnly.FromDateTime(DateTimeOffset.FromUnixTimeSeconds(t.TransactedAt is > 0 ? t.TransactedAt.Value : t.Posted).LocalDateTime),
                Amount: ParseDecimal(t.Amount) ?? 0m,
                Currency: a.Currency ?? "USD",
                Description: string.IsNullOrWhiteSpace(t.Description) ? (t.Memo ?? "(no description)") : t.Description,
                Payee: t.Payee,
                Pending: t.Pending ?? t.Posted == 0)).ToList();

            accounts.Add(new ProviderAccount(
                ExternalId: a.Id,
                Name: a.Name ?? "Account",
                Institution: institution,
                Type: InferType(a.Name, institution, balance, holdings.Count > 0),
                Currency: a.Currency is { Length: 3 } ? a.Currency : "USD",
                Balance: balance,
                AvailableBalance: ParseDecimal(a.AvailableBalance),
                BalanceAsOf: a.BalanceDate > 0 ? DateTimeOffset.FromUnixTimeSeconds(a.BalanceDate) : DateTimeOffset.UtcNow,
                Mask: ExtractMask(a.Name),
                Transactions: transactions,
                Holdings: holdings));
        }

        return new ProviderResult(AccountSource.SimpleFin, accounts, warnings);
    }

    internal static AccountType InferType(string? name, string? institution, decimal balance, bool hasHoldings)
    {
        if (RobinhoodCrypto.Matches(name, institution))
        {
            return AccountType.CryptoExchange;
        }

        var text = $"{name} {institution}".ToUpperInvariant();
        if (hasHoldings || text.Contains("ROBINHOOD", StringComparison.Ordinal) || text.Contains("BROKERAGE", StringComparison.Ordinal)
            || text.Contains("INDIVIDUAL", StringComparison.Ordinal))
        {
            return text.Contains("IRA", StringComparison.Ordinal) || text.Contains("401", StringComparison.Ordinal)
                ? AccountType.Retirement
                : AccountType.Brokerage;
        }

        if (text.Contains("IRA", StringComparison.Ordinal) || text.Contains("401(K)", StringComparison.Ordinal) || text.Contains("401K", StringComparison.Ordinal))
        {
            return AccountType.Retirement;
        }

        if (text.Contains("CREDIT", StringComparison.Ordinal) || text.Contains("CARD", StringComparison.Ordinal)
            || text.Contains("VISA", StringComparison.Ordinal) || text.Contains("MASTERCARD", StringComparison.Ordinal)
            || text.Contains("SAPPHIRE", StringComparison.Ordinal) || text.Contains("FREEDOM", StringComparison.Ordinal)
            || text.Contains("QUICKSILVER", StringComparison.Ordinal) || text.Contains("VENTURE", StringComparison.Ordinal)
            || text.Contains("SAVOR", StringComparison.Ordinal) || text.Contains("ACTIVE CASH", StringComparison.Ordinal)
            || text.Contains("AUTOGRAPH", StringComparison.Ordinal))
        {
            return AccountType.CreditCard;
        }

        if (text.Contains("SAVING", StringComparison.Ordinal))
        {
            return AccountType.Savings;
        }

        if (text.Contains("CHECKING", StringComparison.Ordinal) || text.Contains("DEBIT", StringComparison.Ordinal))
        {
            return AccountType.Checking;
        }

        if (text.Contains("FIDELITY", StringComparison.Ordinal))
        {
            return AccountType.Brokerage;
        }

        return balance < 0 ? AccountType.CreditCard : AccountType.Other;
    }

    private static string? ExtractMask(string? name)
    {
        if (string.IsNullOrEmpty(name))
        {
            return null;
        }

        var digits = new string(name.Reverse().TakeWhile(c => char.IsDigit(c) || c is ' ' or '.' or ')' or '-' or '(' or '*' or 'x' or 'X')
            .Where(char.IsDigit).Reverse().ToArray());
        return digits.Length >= 4 ? digits[^4..] : null;
    }

    private static decimal? ParseDecimal(string? value) =>
        decimal.TryParse(value, NumberStyles.Number | NumberStyles.AllowExponent, CultureInfo.InvariantCulture, out var d) ? d : null;

    internal sealed class AccountSet
    {
        [JsonPropertyName("errors")] public List<string>? Errors { get; set; }
        [JsonPropertyName("errlist")] public List<ErrorItem>? ErrList { get; set; }
        [JsonPropertyName("connections")] public List<Connection>? Connections { get; set; }
        [JsonPropertyName("accounts")] public List<SfAccount>? Accounts { get; set; }

        [JsonIgnore] public List<string>? SkippedAccounts { get; set; }
    }

    internal sealed class ErrorItem
    {
        [JsonPropertyName("code")] public string? Code { get; set; }
        [JsonPropertyName("msg")] public string? Message { get; set; }
    }

    internal sealed class Connection
    {
        [JsonPropertyName("conn_id")] public string? ConnId { get; set; }
        [JsonPropertyName("name")] public string? Name { get; set; }
        [JsonPropertyName("org_id")] public string? OrgId { get; set; }
    }

    internal sealed class Org
    {
        [JsonPropertyName("name")] public string? Name { get; set; }
        [JsonPropertyName("domain")] public string? Domain { get; set; }
    }

    internal sealed class SfAccount
    {
        [JsonPropertyName("id")] public required string Id { get; set; }
        [JsonPropertyName("name")] public string? Name { get; set; }
        [JsonPropertyName("conn_id")] public string? ConnId { get; set; }
        [JsonPropertyName("org")] public Org? Org { get; set; }
        [JsonPropertyName("currency")] public string? Currency { get; set; }
        [JsonPropertyName("balance")] public string? Balance { get; set; }
        [JsonPropertyName("available-balance")] public string? AvailableBalance { get; set; }
        [JsonPropertyName("balance-date")] public long BalanceDate { get; set; }
        [JsonPropertyName("transactions")] public List<SfTransaction>? Transactions { get; set; }
        [JsonPropertyName("holdings")] public List<SfHolding>? Holdings { get; set; }
    }

    internal sealed class SfTransaction
    {
        [JsonPropertyName("id")] public string? Id { get; set; }
        [JsonPropertyName("posted")] public long Posted { get; set; }
        [JsonPropertyName("transacted_at")] public long? TransactedAt { get; set; }
        [JsonPropertyName("amount")] public string? Amount { get; set; }
        [JsonPropertyName("description")] public string? Description { get; set; }
        [JsonPropertyName("payee")] public string? Payee { get; set; }
        [JsonPropertyName("memo")] public string? Memo { get; set; }
        [JsonPropertyName("pending")] public bool? Pending { get; set; }
    }

    internal sealed class SfHolding
    {
        [JsonPropertyName("symbol")] public string? Symbol { get; set; }
        [JsonPropertyName("description")] public string? Description { get; set; }
        [JsonPropertyName("shares")] public string? Shares { get; set; }
        [JsonPropertyName("market_value")] public string? MarketValue { get; set; }
        [JsonPropertyName("cost_basis")] public string? CostBasis { get; set; }
        [JsonPropertyName("purchase_price")] public string? PurchasePrice { get; set; }
    }
}
