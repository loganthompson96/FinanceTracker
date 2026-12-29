using FinanceTracker.Core.Domain;
using FinanceTracker.Core.Providers;
using FinanceTracker.Infrastructure.Data;
using FinanceTracker.Infrastructure.Providers.SimpleFin;
using FinanceTracker.Infrastructure.Services;
using FinanceTracker.Infrastructure.Sync;
using FinanceTracker.Tests;
using Microsoft.EntityFrameworkCore;

namespace FinanceTracker.Core.Tests;

public sealed class RobinhoodCryptoTests
{
    private static ProviderAccount Account(params ProviderHolding[] holdings) => new(
        "RH", "Robinhood Crypto", "Robinhood", AccountType.CryptoExchange, "USD", 500m, null, DateTimeOffset.UtcNow, null, [], holdings);

    [Fact]
    public void A_plain_balance_becomes_bitcoin_at_the_current_price()
    {
        var h = Assert.Single(RobinhoodCrypto.WithBitcoin(Account(), 50_000m).Holdings);
        Assert.Equal(("BTC", 0.01m, 500m), (h.Symbol, h.Quantity, h.Value!.Value));
        Assert.Empty(RobinhoodCrypto.WithBitcoin(Account(), null).Holdings);
    }

    [Fact]
    public void Real_positions_are_kept()
    {
        var result = RobinhoodCrypto.WithBitcoin(Account(
            new("BTC-USD", "Bitcoin", 0.009m, 50_000m, 450m, 300m), new("ETH", "Ethereum", 0.02m, 2_500m, 50m, null)), 60_000m);
        Assert.Equal([("BTC", 0.009m), ("ETH", 0.02m)], result.Holdings.Select(h => (h.Symbol, h.Quantity)));
    }

    [Fact]
    public void A_position_without_a_quantity_uses_its_value()
    {
        var h = Assert.Single(RobinhoodCrypto.WithBitcoin(Account(new ProviderHolding("Bitcoin", null, 0m, null, 450m, null)), 50_000m).Holdings);
        Assert.Equal(("BTC", 0.009m), (h.Symbol, h.Quantity));
    }

    [Fact]
    public async Task Sync_moves_an_existing_brokerage_account_to_crypto()
    {
        var ct = TestContext.Current.CancellationToken;
        using var database = new TestDatabase();
        await using var db = new FinanceDbContext(new DbContextOptionsBuilder<FinanceDbContext>().UseNpgsql(database.ConnectionString).Options);
        await db.Database.MigrateAsync(ct);
        db.Accounts.Add(new Account { Name = "Robinhood Crypto", Source = AccountSource.SimpleFin, ExternalId = "RH", Type = AccountType.Brokerage });
        await db.SaveChangesAsync(ct);

        // Applying a result needs only the database, the summary and the clock.
        var sync = new SyncService(db, null!, null!, null!, [], null!, null!, new SummaryService(db, TimeProvider.System), TimeProvider.System,
            Microsoft.Extensions.Logging.Abstractions.NullLogger<SyncService>.Instance);
        await sync.ApplyAsync(new ProviderResult(AccountSource.SimpleFin, [RobinhoodCrypto.WithBitcoin(Account(), 50_000m)], []), ct);

        var account = await db.Accounts.AsNoTracking().Include(a => a.Holdings).SingleAsync(ct);
        Assert.Equal(AccountType.CryptoExchange, account.Type);
        Assert.Equal(0.01m, Assert.Single(account.Holdings).Quantity);
    }
}
