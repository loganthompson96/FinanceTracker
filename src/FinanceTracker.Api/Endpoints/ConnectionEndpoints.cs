using System.ComponentModel.DataAnnotations;
using FinanceTracker.Core.Domain;
using FinanceTracker.Infrastructure.Data;
using FinanceTracker.Infrastructure.Providers;
using FinanceTracker.Infrastructure.Providers.Chains;
using FinanceTracker.Infrastructure.Providers.Coinbase;
using FinanceTracker.Infrastructure.Providers.SimpleFin;
using FinanceTracker.Infrastructure.Services;
using FinanceTracker.Infrastructure.Sync;
using Microsoft.EntityFrameworkCore;

namespace FinanceTracker.Api.Endpoints;

public sealed record SimpleFinConnectRequest
{
    [Required, StringLength(2048, MinimumLength = 10)] public required string SetupToken { get; init; }
}

public sealed record CoinbaseConnectRequest
{
    [Required, StringLength(8192, MinimumLength = 20)] public required string KeyJson { get; init; }
}

public sealed record ApiKeyRequest
{
    [Required, StringLength(256, MinimumLength = 8)] public required string ApiKey { get; init; }
}

public sealed record WalletRequest
{
    public Chain Chain { get; init; }
    [Required, StringLength(128, MinimumLength = 20)] public required string Address { get; init; }
    [StringLength(80)] public string? Label { get; init; }
}

public static class ConnectionEndpoints
{
    public static void MapConnectionEndpoints(this RouteGroupBuilder api)
    {
        api.MapGet("/connections", async (FinanceDbContext db, CancellationToken ct) =>
        {
            var creds = await db.Credentials.AsNoTracking().ToListAsync(ct);
            object? Describe(CredentialKind kind) => creds.FirstOrDefault(c => c.Kind == kind) is { } c
                ? new { Connected = true, c.Label, c.CreatedAt, c.LastSyncAt, c.LastSyncError }
                : new { Connected = false };
            var wallets = await db.WalletAddresses.AsNoTracking().OrderBy(w => w.Chain).ToListAsync(ct);
            return new
            {
                SimpleFin = Describe(CredentialKind.SimpleFinAccessUrl),
                Coinbase = Describe(CredentialKind.CoinbaseApiKey),
                Etherscan = Describe(CredentialKind.EtherscanApiKey),
                Wallets = wallets.Select(w => new { w.Id, w.Chain, w.Address, w.Label, w.LastSyncAt, w.LastSyncError }),
            };
        });

        var conn = api.MapGroup("/connections");

        conn.MapPost("/simplefin", async (SimpleFinConnectRequest body, SimpleFinClient client, CredentialStore store, SyncService sync, SummaryService summary, CancellationToken ct) =>
        {
            try
            {
                var accessUrl = await client.ClaimSetupTokenAsync(body.SetupToken, ct);
                await store.SaveAsync(CredentialKind.SimpleFinAccessUrl, accessUrl, $"Connected {DateTime.Now:MMM d, yyyy}", ct);
            }
            catch (ProviderException ex)
            {
                return Results.Problem(ex.Message, statusCode: StatusCodes.Status400BadRequest);
            }
            catch (Exception ex) when (ProviderErrors.IsTransient(ex))
            {
                return Results.Problem("Couldn't reach SimpleFIN.", statusCode: StatusCodes.Status502BadGateway);
            }

            var outcome = await sync.SyncSimpleFinAsync(force: true, ct);
            await summary.RecordSnapshotAsync(ct);
            return Results.Ok(outcome);
        }).RequireRateLimiting("sync");

        conn.MapPost("/coinbase", async (CoinbaseConnectRequest body, CoinbaseClient client, CredentialStore store, SyncService sync, SummaryService summary, CancellationToken ct) =>
        {
            try
            {
                var key = CoinbaseApiKey.Parse(body.KeyJson);
                await client.FetchAsync(key, ct); // verify before storing
                await store.SaveAsync(CredentialKind.CoinbaseApiKey, body.KeyJson, key.Name.Split('/')[^1] is var id && id.Length > 8 ? $"Key …{id[^8..]}" : "API key", ct);
            }
            catch (ProviderException ex)
            {
                return Results.Problem(ex.Message, statusCode: StatusCodes.Status400BadRequest);
            }
            catch (Exception ex) when (ProviderErrors.IsTransient(ex))
            {
                return Results.Problem("Couldn't reach Coinbase.", statusCode: StatusCodes.Status502BadGateway);
            }

            var outcome = await sync.SyncCoinbaseAsync(ct);
            await summary.RecordSnapshotAsync(ct);
            return Results.Ok(outcome);
        }).RequireRateLimiting("sync");

        conn.MapPost("/etherscan", async (ApiKeyRequest body, CredentialStore store, CancellationToken ct) =>
        {
            await store.SaveAsync(CredentialKind.EtherscanApiKey, body.ApiKey.Trim(), "Etherscan API key", ct);
            return Results.NoContent();
        });

        conn.MapDelete("/{kind}", async (string kind, bool? removeAccounts, CredentialStore store, FinanceDbContext db, SummaryService summary, CancellationToken ct) =>
        {
            (CredentialKind Kind, AccountSource? Source)? target = kind.ToLowerInvariant() switch
            {
                "simplefin" => (CredentialKind.SimpleFinAccessUrl, AccountSource.SimpleFin),
                "coinbase" => (CredentialKind.CoinbaseApiKey, AccountSource.Coinbase),
                "etherscan" => (CredentialKind.EtherscanApiKey, null),
                _ => null,
            };
            if (target is not { } t)
            {
                return Results.NotFound();
            }

            await store.DeleteAsync(t.Kind, ct);
            if (removeAccounts == true && t.Source is { } source)
            {
                await db.Accounts.Where(a => a.Source == source).ExecuteDeleteAsync(ct);
                await summary.RecordSnapshotAsync(ct);
            }

            return Results.NoContent();
        });

        api.MapPost("/wallets", async (WalletRequest body, FinanceDbContext db, SyncService sync, SummaryService summary, CancellationToken ct) =>
        {
            var address = body.Address.Trim();
            if (!AddressValidator.IsValid(body.Chain, address))
            {
                return Results.ValidationProblem(new Dictionary<string, string[]>
                {
                    ["address"] = [$"That isn't a valid public {body.Chain} address."],
                });
            }

            if (await db.WalletAddresses.AnyAsync(w => w.Chain == body.Chain && w.Address == address, ct))
            {
                return Results.Problem("That address is already added.", statusCode: StatusCodes.Status409Conflict);
            }

            var wallet = new WalletAddress { Chain = body.Chain, Address = address, Label = string.IsNullOrWhiteSpace(body.Label) ? null : body.Label.Trim() };
            db.WalletAddresses.Add(wallet);
            await db.SaveChangesAsync(ct);
            var outcome = await sync.SyncWalletsAsync(ct);
            await summary.RecordSnapshotAsync(ct);
            return Results.Ok(outcome);
        }).RequireRateLimiting("sync");

        api.MapDelete("/wallets/{id:guid}", async (Guid id, FinanceDbContext db, SyncService sync, SummaryService summary, CancellationToken ct) =>
        {
            var wallet = await db.WalletAddresses.FindAsync([id], ct);
            if (wallet is null)
            {
                return Results.NotFound();
            }

            db.WalletAddresses.Remove(wallet);
            await db.SaveChangesAsync(ct);
            await sync.SyncWalletsAsync(ct); // rebuild the combined wallet without this address
            await summary.RecordSnapshotAsync(ct);
            return Results.NoContent();
        });

        api.MapPost("/sync", async (SyncService sync, CancellationToken ct) => await sync.SyncAllAsync(ct))
            .RequireRateLimiting("sync");

        // Coinbase + self-custody wallets only; never calls SimpleFIN, so it doesn't use its daily quota.
        api.MapPost("/sync/crypto", async (SyncService sync, SummaryService summary, CancellationToken ct) =>
        {
            var results = new[] { await sync.SyncCoinbaseAsync(ct), await sync.SyncWalletsAsync(ct) };
            await summary.RecordSnapshotAsync(ct);
            return results.Where(r => r.Accounts > 0 || r.Success || r.Messages.Count > 0 && r.Messages[0] != "Not connected.");
        }).RequireRateLimiting("sync");

        api.MapPost("/sync/simplefin", async (bool? force, SyncService sync, SummaryService summary, CancellationToken ct) =>
        {
            var outcome = await sync.SyncSimpleFinAsync(force ?? false, ct);
            await summary.RecordSnapshotAsync(ct);
            return outcome;
        }).RequireRateLimiting("sync");
    }
}
