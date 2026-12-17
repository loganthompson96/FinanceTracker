using FinanceTracker.Infrastructure.Data;
using FinanceTracker.Infrastructure.Security;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace FinanceTracker.Infrastructure.Sync;

/// <summary>
/// Locks the vault after inactivity and, while unlocked, periodically refreshes data:
/// market/crypto sources hourly, SimpleFIN every 6 hours (to stay inside its daily quota).
/// </summary>
public sealed class BackgroundJobs(
    IServiceScopeFactory scopes,
    VaultKeyHolder keys,
    VaultService vault,
    TimeProvider time,
    Microsoft.Extensions.Options.IOptions<Demo.DemoOptions> demo,
    ILogger<BackgroundJobs> logger) : BackgroundService
{
    private static readonly TimeSpan SimpleFinInterval = TimeSpan.FromHours(6);
    private static readonly TimeSpan MarketInterval = TimeSpan.FromHours(1);
    private DateTimeOffset _lastMarketSync = DateTimeOffset.MinValue;

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (demo.Value.Enabled)
        {
            return; // the demo stays unlocked and has nothing to sync
        }

        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(30), time);
        while (await timer.WaitForNextTickAsync(stoppingToken))
        {
            if (!keys.IsUnlocked)
            {
                continue;
            }

            var idleLimit = TimeSpan.FromMinutes(Math.Max(1, keys.IdleLockMinutes));
            if (time.GetUtcNow() - keys.LastActivity > idleLimit)
            {
                vault.Lock();
                continue;
            }

            try
            {
                await RunScheduledSyncAsync(stoppingToken);
            }
            catch (VaultLockedException)
            {
                // Locked mid-run; nothing to do.
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                logger.LogError("Scheduled sync failed: {Error}", ex.GetType().Name);
            }
        }
    }

    private async Task RunScheduledSyncAsync(CancellationToken ct)
    {
        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<FinanceDbContext>();
        var sync = scope.ServiceProvider.GetRequiredService<SyncService>();
        var now = time.GetUtcNow();
        var ran = false;

        var simpleFin = await db.Credentials.AsNoTracking()
            .SingleOrDefaultAsync(c => c.Kind == Core.Domain.CredentialKind.SimpleFinAccessUrl, ct);
        if (simpleFin is not null && (simpleFin.LastSyncAt is null || now - simpleFin.LastSyncAt > SimpleFinInterval))
        {
            await sync.SyncSimpleFinAsync(force: false, ct);
            ran = true;
        }

        if (now - _lastMarketSync > MarketInterval)
        {
            _lastMarketSync = now;
            await sync.SyncCoinbaseAsync(ct);
            await sync.SyncWalletsAsync(ct);
            ran = true;
        }

        if (ran)
        {
            await scope.ServiceProvider.GetRequiredService<Services.SummaryService>().RecordSnapshotAsync(ct);
        }
    }

    public override async Task StopAsync(CancellationToken cancellationToken)
    {
        await base.StopAsync(cancellationToken);
        vault.Lock();
    }
}
