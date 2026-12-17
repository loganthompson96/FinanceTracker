using System.Globalization;
using System.Text.Json;

namespace FinanceTracker.Infrastructure.Providers.Pricing;


public interface IPriceService
{
    /// <summary>USD prices keyed by upper-case symbol. Unknown symbols are absent.</summary>
    Task<IReadOnlyDictionary<string, decimal>> GetUsdPricesAsync(CancellationToken ct);
}

/// <summary>
/// USD spot prices from Coinbase's public, keyless exchange-rates endpoint, cached for 5 minutes.
/// </summary>
public sealed class CoinbaseRatesPriceService(IHttpClientFactory httpFactory, TimeProvider time) : IPriceService, IDisposable
{
    public const string HttpClientName = "prices";
    private static readonly TimeSpan CacheDuration = TimeSpan.FromMinutes(5);

    /// <summary>Wrapped/bridged tokens priced as their underlying asset.</summary>
    private static readonly Dictionary<string, string> Aliases = new(StringComparer.OrdinalIgnoreCase)
    {
        ["WETH"] = "ETH",
        ["WBTC"] = "BTC",
        ["CBBTC"] = "BTC",
        ["WSOL"] = "SOL",
        ["USDC.E"] = "USDC",
    };

    private readonly SemaphoreSlim _gate = new(1, 1);
    private Dictionary<string, decimal> _cache = new(StringComparer.OrdinalIgnoreCase);
    private DateTimeOffset _fetchedAt = DateTimeOffset.MinValue;

    public async Task<IReadOnlyDictionary<string, decimal>> GetUsdPricesAsync(CancellationToken ct)
    {
        await _gate.WaitAsync(ct);
        try
        {
            if (time.GetUtcNow() - _fetchedAt < CacheDuration && _cache.Count > 0)
            {
                return _cache;
            }

            var http = httpFactory.CreateClient(HttpClientName);
            using var response = await http.GetAsync(new Uri("https://api.coinbase.com/v2/exchange-rates?currency=USD"), ct);
            response.EnsureSuccessStatusCode();
            await using var stream = await response.Content.ReadAsStreamAsync(ct);
            using var doc = await JsonDocument.ParseAsync(stream, cancellationToken: ct);
            var prices = new Dictionary<string, decimal>(StringComparer.OrdinalIgnoreCase) { ["USD"] = 1m };
            foreach (var rate in doc.RootElement.GetProperty("data").GetProperty("rates").EnumerateObject())
            {
                if (decimal.TryParse(rate.Value.GetString(), NumberStyles.Float, CultureInfo.InvariantCulture, out var perUsd) && perUsd > 0m)
                {
                    prices[rate.Name] = Math.Round(1m / perUsd, 8);
                }
            }

            foreach (var (alias, target) in Aliases)
            {
                if (!prices.ContainsKey(alias) && prices.TryGetValue(target, out var p))
                {
                    prices[alias] = p;
                }
            }

            _cache = prices;
            _fetchedAt = time.GetUtcNow();
            return _cache;
        }
        catch (Exception ex) when (ProviderErrors.IsTransient(ex) && _cache.Count > 0)
        {
            return _cache; // serve stale prices rather than failing a sync
        }
        finally
        {
            _gate.Release();
        }
    }

    public void Dispose() => _gate.Dispose();
}
