using System.ComponentModel.DataAnnotations;
using FinanceTracker.Core.Domain;
using FinanceTracker.Infrastructure.Data;
using FinanceTracker.Infrastructure.Services;
using Microsoft.EntityFrameworkCore;

namespace FinanceTracker.Api.Endpoints;

public sealed record ManualAssetRequest
{
    [Required, StringLength(120, MinimumLength = 1)] public required string Name { get; init; }
    [StringLength(64)] public string? Category { get; init; }
    [Range(0, 1_000_000_000)] public decimal Value { get; init; }
    public DateOnly? AsOf { get; init; }
    [StringLength(2000)] public string? Notes { get; init; }
}

/// <summary>Manually valued assets such as vested company stock. Every value change is kept as history.</summary>
public static class ManualAssetEndpoints
{
    public static void MapManualAssetEndpoints(this RouteGroupBuilder api)
    {
        var group = api.MapGroup("/manual-assets");

        group.MapGet("/", async (FinanceDbContext db, CancellationToken ct) =>
        {
            var assets = await db.ManualAssets.AsNoTracking().Include(a => a.History).OrderBy(a => a.Name).ToListAsync(ct);
            return assets.Select(a => new
            {
                a.Id, a.Name, a.Category, a.Value, a.AsOf, a.Notes,
                History = a.History.OrderBy(h => h.AsOf).Select(h => new { h.Id, h.Value, h.AsOf, h.Note }),
            });
        });

        group.MapPost("/", async (ManualAssetRequest body, FinanceDbContext db, SummaryService summary, CancellationToken ct) =>
        {
            var asOf = ClampDate(body.AsOf, summary.Today);
            var asset = new ManualAsset
            {
                Name = body.Name.Trim(),
                Category = string.IsNullOrWhiteSpace(body.Category) ? "Equity" : body.Category.Trim(),
                Value = body.Value,
                AsOf = asOf,
                Notes = body.Notes,
            };
            asset.History.Add(new ManualAssetValue { Value = body.Value, AsOf = asOf, Note = "Initial value" });
            db.ManualAssets.Add(asset);
            await db.SaveChangesAsync(ct);
            await summary.RecordSnapshotAsync(ct);
            return Results.Created($"/api/manual-assets/{asset.Id}", new { asset.Id });
        });

        group.MapPut("/{id:guid}", async (Guid id, ManualAssetRequest body, FinanceDbContext db, SummaryService summary, CancellationToken ct) =>
        {
            var asset = await db.ManualAssets.FindAsync([id], ct);
            if (asset is null)
            {
                return Results.NotFound();
            }

            var asOf = ClampDate(body.AsOf, summary.Today);
            if (asset.Value != body.Value || asset.AsOf != asOf)
            {
                db.ManualAssetValues.Add(new ManualAssetValue { ManualAssetId = id, Value = body.Value, AsOf = asOf });
            }

            asset.Name = body.Name.Trim();
            asset.Category = string.IsNullOrWhiteSpace(body.Category) ? asset.Category : body.Category.Trim();
            asset.Value = body.Value;
            asset.AsOf = asOf;
            asset.Notes = body.Notes;
            await db.SaveChangesAsync(ct);
            await summary.RecordSnapshotAsync(ct);
            return Results.NoContent();
        });

        group.MapDelete("/{id:guid}", async (Guid id, FinanceDbContext db, SummaryService summary, CancellationToken ct) =>
        {
            if (await db.ManualAssets.Where(a => a.Id == id).ExecuteDeleteAsync(ct) == 0)
            {
                return Results.NotFound();
            }

            await summary.RecordSnapshotAsync(ct);
            return Results.NoContent();
        });

        api.MapGet("/investments", InvestmentsAsync);
    }

    internal static async Task<IEnumerable<object>> InvestmentsAsync(FinanceDbContext db, CancellationToken ct)
    {
        AccountType[] types = [AccountType.Brokerage, AccountType.Retirement, AccountType.CryptoExchange, AccountType.CryptoWallet, AccountType.Equity];
        var accounts = await db.Accounts.AsNoTracking().Include(a => a.Holdings)
            .Where(a => types.Contains(a.Type) && !a.IsHidden).ToListAsync(ct);
        return accounts.OrderByDescending(a => a.Balance).Select(a => (object)new
        {
            a.Id, a.Name, a.Institution, a.Type, a.Source, a.Balance, a.BalanceAsOf,
            Holdings = a.Holdings.OrderByDescending(h => h.Value ?? 0m)
                .Select(h => new { h.Symbol, h.Name, h.Quantity, h.Price, h.Value, h.CostBasis, h.UnderlyingSymbol, h.UnderlyingQuantity }).ToList(),
        }).ToList();
    }

    private static DateOnly ClampDate(DateOnly? value, DateOnly today) => value is { } v && v <= today ? v : today;
}
