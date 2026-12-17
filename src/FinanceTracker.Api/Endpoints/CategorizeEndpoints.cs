using System.ComponentModel.DataAnnotations;
using FinanceTracker.Core.Domain;
using FinanceTracker.Infrastructure.Data;
using Microsoft.EntityFrameworkCore;

namespace FinanceTracker.Api.Endpoints;

public sealed record CategorizeItem
{
    [Required] public Guid TransactionId { get; init; }
    [Required, StringLength(64, MinimumLength = 1)] public required string Category { get; init; }
}

public sealed record CategorizeBatchRequest
{
    [Required, MinLength(1), MaxLength(200)] public List<CategorizeItem> Items { get; init; } = [];

    /// <summary>Also add a rule per payee so future transactions get the same category automatically.</summary>
    public bool CreateRules { get; init; }
}

/// <summary>
/// Bulk categorizing for Claude (MCP). Only bank and credit card transactions can be changed, only their
/// category, only to a known category, and never one the user set themselves.
/// </summary>
public static class CategorizeEndpoints
{
    public static readonly AccountType[] SpendingAccountTypes = [AccountType.Checking, AccountType.Savings, AccountType.CreditCard];

    public static void MapCategorizeEndpoints(this RouteGroupBuilder api)
    {
        api.MapGet("/categorize/transactions", async (bool? includeCategorized, DateOnly? from, DateOnly? to, int? limit, FinanceDbContext db, CancellationToken ct) =>
        {
            var query = db.Transactions.AsNoTracking()
                .Where(t => SpendingAccountTypes.Contains(t.Account!.Type) && !t.Account.IsHidden && !t.Pending);
            query = includeCategorized == true
                ? query.Where(t => !t.CategoryIsManual || t.CategorizedByClaude)
                : query.Where(t => t.Category == null);
            if (from is { } f) query = query.Where(t => t.Date >= f);
            if (to is { } tt) query = query.Where(t => t.Date <= tt);

            var total = await query.CountAsync(ct);
            var items = await query.OrderByDescending(t => t.Date).Take(Math.Clamp(limit ?? 100, 1, 200))
                .Select(t => new
                {
                    t.Id, t.Date, t.Amount, t.Description, t.Payee, t.Category,
                    Account = t.Account!.Name, AccountType = t.Account.Type,
                })
                .ToListAsync(ct);
            var categories = await CategoriesAsync(db, ct);
            return new { total, returned = items.Count, categories, items };
        });

        api.MapPost("/categorize", async (CategorizeBatchRequest body, FinanceDbContext db, CancellationToken ct) =>
        {
            var allowed = (await CategoriesAsync(db, ct)).ToDictionary(c => c, StringComparer.OrdinalIgnoreCase);
            var ids = body.Items.Select(i => i.TransactionId).Distinct().ToList();
            var transactions = await db.Transactions.Include(t => t.Account)
                .Where(t => ids.Contains(t.Id)).ToDictionaryAsync(t => t.Id, ct);

            var updated = 0;
            var rulesAdded = 0;
            var skipped = new List<object>();
            var newRules = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var item in body.Items)
            {
                string? reason = null;
                if (!transactions.TryGetValue(item.TransactionId, out var tx))
                {
                    reason = "not found";
                }
                else if (!SpendingAccountTypes.Contains(tx.Account!.Type))
                {
                    reason = "only checking, savings and credit card transactions can be categorized";
                }
                else if (tx.CategoryIsManual && !tx.CategorizedByClaude)
                {
                    reason = "the user set this category themselves";
                }
                else if (!allowed.TryGetValue(item.Category.Trim(), out var category))
                {
                    reason = $"unknown category '{item.Category}'";
                }
                else
                {
                    tx.Category = category;
                    tx.CategoryIsManual = true; // keeps sync rules from overwriting it
                    tx.CategorizedByClaude = true;
                    updated++;

                    var pattern = (tx.Payee ?? tx.Description).Trim();
                    pattern = pattern.Length > 128 ? pattern[..128] : pattern;
                    if (body.CreateRules && pattern.Length >= 3 && newRules.Add(pattern)
                        && !await db.CategoryRules.AnyAsync(r => r.Pattern == pattern, ct))
                    {
                        db.CategoryRules.Add(new CategoryRule { Pattern = pattern, Category = category });
                        rulesAdded++;
                    }
                }

                if (reason is not null)
                {
                    skipped.Add(new { item.TransactionId, reason });
                }
            }

            await db.SaveChangesAsync(ct);
            return Results.Ok(new { updated, rulesAdded, skipped });
        });
    }

    private static async Task<List<string>> CategoriesAsync(FinanceDbContext db, CancellationToken ct)
    {
        var used = await db.Transactions.AsNoTracking().Where(t => t.Category != null).Select(t => t.Category!).Distinct().ToListAsync(ct);
        return TransactionEndpoints.DefaultCategories.Union(used, StringComparer.OrdinalIgnoreCase).Order(StringComparer.OrdinalIgnoreCase).ToList();
    }
}
