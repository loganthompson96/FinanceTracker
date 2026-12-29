using System.ComponentModel.DataAnnotations;
using FinanceTracker.Core;
using FinanceTracker.Core.Domain;
using FinanceTracker.Infrastructure.Data;
using FinanceTracker.Infrastructure.Services;
using Microsoft.EntityFrameworkCore;

namespace FinanceTracker.Api.Endpoints;

public sealed record AccountUpdateRequest
{
    [StringLength(120, MinimumLength = 1)] public string? Name { get; init; }
    public AccountType? Type { get; init; }
    public bool? IsHidden { get; init; }

    /// <summary>Count pending deposits/charges in the balance (checking and savings only).</summary>
    public bool? IncludePending { get; init; }

    /// <summary>Only honored for manual/import accounts.</summary>
    [Range(-1_000_000_000, 1_000_000_000)] public decimal? Balance { get; init; }
}

public sealed record ManualAccountRequest
{
    [Required, StringLength(120, MinimumLength = 1)] public required string Name { get; init; }
    [StringLength(120)] public string? Institution { get; init; }
    public AccountType Type { get; init; } = AccountType.Checking;
    [Range(-1_000_000_000, 1_000_000_000)] public decimal Balance { get; init; }
}

public static class AccountEndpoints
{
    public static void MapAccountEndpoints(this RouteGroupBuilder api)
    {
        var group = api.MapGroup("/accounts");

        group.MapGet("/", ListAsync);

        group.MapGet("/{id:guid}", async (Guid id, FinanceDbContext db, SummaryService summary, CancellationToken ct) =>
        {
            var account = await db.Accounts.AsNoTracking().Include(a => a.Holdings).SingleOrDefaultAsync(a => a.Id == id, ct);
            if (account is null)
            {
                return Results.NotFound();
            }

            var history = await db.BalanceSnapshots.AsNoTracking().Where(s => s.AccountId == id).OrderBy(s => s.Date)
                .Select(s => new { s.Date, s.Balance }).ToListAsync(ct);
            return Results.Ok(new
            {
                account.Id, account.Name, account.Institution, account.Type, account.Source, account.Mask, account.Currency,
                account.Balance, account.PostedBalance, account.AvailableBalance, account.PendingAmount, account.IncludePending,
                account.BalanceAsOf, account.IsHidden,
                Holdings = HoldingView.ListFor(account, summary.Today),
                History = history,
            });
        });

        group.MapPost("/", async (ManualAccountRequest body, FinanceDbContext db, CancellationToken ct) =>
        {
            var account = new Account
            {
                Name = body.Name.Trim(),
                Institution = body.Institution?.Trim(),
                Type = body.Type,
                Source = AccountSource.Manual,
                ExternalId = Guid.NewGuid().ToString("N"),
                Balance = body.Balance,
                PostedBalance = body.Balance,
                BalanceAsOf = DateTimeOffset.UtcNow,
            };
            db.Accounts.Add(account);
            await db.SaveChangesAsync(ct);
            return Results.Created($"/api/accounts/{account.Id}", new { account.Id });
        });

        group.MapPatch("/{id:guid}", async (Guid id, AccountUpdateRequest body, FinanceDbContext db, CancellationToken ct) =>
        {
            var account = await db.Accounts.FindAsync([id], ct);
            if (account is null)
            {
                return Results.NotFound();
            }

            if (body.Name is not null) account.Name = body.Name.Trim();
            if (body.Type is { } type) account.Type = type;
            if (body.IsHidden is { } hidden) account.IsHidden = hidden;
            if (body.IncludePending is { } includePending) account.IncludePending = includePending;
            if (body.Balance is { } balance)
            {
                if (account.Source is not (AccountSource.Manual or AccountSource.Import))
                {
                    return Results.Problem("Balances of synced accounts come from the provider.", statusCode: 400);
                }

                account.PostedBalance = balance;
                account.AvailableBalance = null;
                account.PendingAmount = null;
                account.BalanceAsOf = DateTimeOffset.UtcNow;
            }

            account.RecomputeBalance();

            await db.SaveChangesAsync(ct);
            return Results.NoContent();
        });

        group.MapDelete("/{id:guid}", async (Guid id, FinanceDbContext db, CancellationToken ct) =>
            await db.Accounts.Where(a => a.Id == id).ExecuteDeleteAsync(ct) > 0 ? Results.NoContent() : Results.NotFound());
    }

    internal static async Task<IEnumerable<object>> ListAsync(FinanceDbContext db, SummaryService summary, CancellationToken ct)
    {
        var accounts = await db.Accounts.AsNoTracking().Include(a => a.Holdings).OrderBy(a => a.Institution).ThenBy(a => a.Name).ToListAsync(ct);
        var counts = await db.Transactions.AsNoTracking().GroupBy(t => t.AccountId)
            .Select(g => new { g.Key, Count = g.Count() }).ToDictionaryAsync(g => g.Key, g => g.Count, ct);
        return accounts.Select(a => (object)new
        {
            a.Id, a.Name, a.Institution, a.Type, a.Source, a.Mask, a.Currency, a.Balance, a.PostedBalance, a.AvailableBalance, a.PendingAmount,
            a.IncludePending, a.BalanceAsOf, a.IsHidden,
            HoldingCount = a.Holdings.Count,
            BtcAmount = a.Holdings.Sum(h => BitcoinHoldings.BtcAmount(a.Type, h, summary.Today) ?? 0m),
            FbtcShares = a.Holdings.Where(h => BitcoinHoldings.IsFbtc(a.Type, h)).Sum(h => h.Quantity),
            FbtcValue = BitcoinHoldings.FbtcValue(a),
            TransactionCount = counts.GetValueOrDefault(a.Id),
        }).ToList();
    }
}
