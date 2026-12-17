using System.Text.Json;
using FinanceTracker.Core.Domain;
using FinanceTracker.Infrastructure.Providers.Coinbase;

namespace FinanceTracker.Core.Tests;

public class TransferTests
{
    private static JsonElement Json(string json) => JsonDocument.Parse(json).RootElement;

    [Fact]
    public void Bitcoin_send_to_address_is_detected()
    {
        var t = Json("""
            { "id": "t1", "type": "send", "amount": { "amount": "-0.0123", "currency": "BTC" },
              "network": { "status": "confirmed", "hash": "abc123", "network_name": "bitcoin" },
              "to": { "resource": "bitcoin_address", "address": "bc1qar0srrr7xfkvy5l643lydnw9re59gtzzwf5mdq" } }
            """);
        var transfer = CoinbaseClient.ExtractTransfer(t, "BTC", 0.0123m);

        Assert.NotNull(transfer);
        Assert.Equal(Chain.Bitcoin, transfer.Chain);
        Assert.Equal("bc1qar0srrr7xfkvy5l643lydnw9re59gtzzwf5mdq", transfer.Address);
        Assert.Equal("abc123", transfer.NetworkTxHash);
    }

    [Fact]
    public void Send_to_email_is_ignored()
    {
        var t = Json("""{ "id": "t2", "type": "send", "to": { "resource": "email", "email": "friend@example.com" } }""");
        Assert.Null(CoinbaseClient.ExtractTransfer(t, "BTC", 1m));
    }

    [Fact]
    public void Invalid_address_is_ignored()
    {
        var t = Json("""{ "id": "t3", "type": "send", "to": { "resource": "bitcoin_address", "address": "not-an-address" } }""");
        Assert.Null(CoinbaseClient.ExtractTransfer(t, "BTC", 1m));
    }
}

public class WalletMergeTests
{
    [Fact]
    public void Same_asset_on_several_addresses_becomes_one_holding()
    {
        var merged = Infrastructure.Sync.SyncService.MergeHoldings(
        [
            (Chain.Bitcoin, new Providers.ProviderHolding("BTC", "Bitcoin", 0.005m, 46000m, 230m, null)),
            (Chain.Bitcoin, new Providers.ProviderHolding("BTC", "Bitcoin", 0.075m, 46000m, 3450m, null)),
            (Chain.Ethereum, new Providers.ProviderHolding("ETH", "Ether", 1m, 1500m, 1500m, null)),
            (Chain.Base, new Providers.ProviderHolding("ETH", "Ether", 0.5m, 1500m, 750m, null)),
        ]);

        Assert.Equal(2, merged.Count);
        var btc = merged.Single(h => h.Symbol == "BTC");
        Assert.Equal(0.08m, btc.Quantity);
        Assert.Equal(3680m, btc.Value);
        Assert.Equal("Bitcoin", btc.Name);
        var eth = merged.Single(h => h.Symbol == "ETH");
        Assert.Equal(1.5m, eth.Quantity);
        Assert.Equal("Ether · Ethereum + Base", eth.Name);
    }
}
