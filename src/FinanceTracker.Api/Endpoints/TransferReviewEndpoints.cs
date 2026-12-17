using System.ComponentModel.DataAnnotations;
using FinanceTracker.Core.Domain;
using FinanceTracker.Infrastructure.Data;
using FinanceTracker.Infrastructure.Services;
using FinanceTracker.Infrastructure.Sync;
using Microsoft.EntityFrameworkCore;

namespace FinanceTracker.Api.Endpoints;

public sealed record TransferAnswerRequest
{
    /// <summary>True if the destination address is the user's own wallet.</summary>
    public bool Mine { get; init; }

    [StringLength(80)] public string? Label { get; init; }
}

/// <summary>"Was this send to your wallet?" prompts for crypto sent out of Coinbase.</summary>
public static class TransferReviewEndpoints
{
    public static void MapTransferReviewEndpoints(this RouteGroupBuilder api)
    {
        var group = api.MapGroup("/transfer-reviews");

        group.MapGet("/", async (TransferReviewStatus? status, FinanceDbContext db, CancellationToken ct) =>
        {
            var query = db.TransferReviews.AsNoTracking();
            if (status is { } s) query = query.Where(r => r.Status == s);
            var rows = await query.ToListAsync(ct);
            return rows.OrderByDescending(r => r.Date).Select(r => new
            {
                r.Id, r.Chain, r.Address, r.Amount, r.Symbol, r.UsdAmount, r.Date, r.NetworkTxHash, r.Status, r.ResolvedAt,
            });
        });

        group.MapPost("/{id:guid}", async (Guid id, TransferAnswerRequest body, FinanceDbContext db, SyncService sync, SummaryService summary, CancellationToken ct) =>
        {
            var review = await db.TransferReviews.FindAsync([id], ct);
            if (review is null)
            {
                return Results.NotFound();
            }

            review.Status = body.Mine ? TransferReviewStatus.Mine : TransferReviewStatus.NotMine;
            review.ResolvedAt = DateTimeOffset.UtcNow;

            var walletAdded = false;
            if (body.Mine && !await db.WalletAddresses.AnyAsync(w => w.Chain == review.Chain && w.Address == review.Address, ct))
            {
                var label = string.IsNullOrWhiteSpace(body.Label) ? null : body.Label.Trim();
                db.WalletAddresses.Add(new WalletAddress { Chain = review.Chain, Address = review.Address, Label = label });
                walletAdded = true;
            }

            // Every other send to the same address gets the same answer.
            var siblings = await db.TransferReviews
                .Where(r => r.Id != id && r.Chain == review.Chain && r.Address == review.Address && r.Status == TransferReviewStatus.Pending)
                .ToListAsync(ct);
            foreach (var s in siblings)
            {
                s.Status = review.Status;
                s.ResolvedAt = review.ResolvedAt;
            }

            await db.SaveChangesAsync(ct);

            if (walletAdded)
            {
                await sync.SyncWalletsAsync(ct);
                await summary.RecordSnapshotAsync(ct);
            }

            return Results.Ok(new { walletAdded, alsoResolved = siblings.Count });
        });
    }
}
