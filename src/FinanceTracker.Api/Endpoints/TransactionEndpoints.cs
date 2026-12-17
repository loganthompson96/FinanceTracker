using System.ComponentModel.DataAnnotations;
using FinanceTracker.Core;
using FinanceTracker.Core.Domain;
using FinanceTracker.Infrastructure.Data;
using Microsoft.EntityFrameworkCore;

namespace FinanceTracker.Api.Endpoints;

public sealed record CategorizeRequest
{
    [StringLength(64)] public string? Category { get; init; }

    /// <summary>Also create a rule so future transactions from this payee get the same category.</summary>
    public bool CreateRule { get; init; }
}

public sealed record CategoryRuleRequest
{
    [Required, StringLength(128, MinimumLength = 2)] public required string Pattern { get; init; }
    [Required, StringLength(64, MinimumLength = 1)] public required string Category { get; init; }
    [Range(0, 1000)] public int Priority { get; init; }
}

public static class TransactionEndpoints
{
    public static readonly string[] DefaultCategories =
    [
        "Groceries", "Dining", "Shopping", "Transportation", "Gas", "Auto", "Housing", "Utilities", "Subscriptions",
        "Entertainment", "Travel", "Health", "Insurance", "Education", "Income", "Transfer", "Credit Card Payment",
        "Loan Payment", "Investing", "Fees", "Gifts", "Personal Care", "Other",
    ];

    public static void MapTransactionEndpoints(this RouteGroupBuilder api)
    {
        api.MapGet("/transactions", SearchAsync);

        api.MapPatch("/transactions/{id:guid}", async (Guid id, CategorizeRequest body, FinanceDbContext db, CancellationToken ct) =>
        {
            var tx = await db.Transactions.FindAsync([id], ct);
            if (tx is null)
            {
                return Results.NotFound();
            }

            var category = string.IsNullOrWhiteSpace(body.Category) ? null : body.Category.Trim();
            tx.Category = category;
            tx.CategoryIsManual = category is not null;
            if (body.CreateRule && category is not null)
            {
                var pattern = (tx.Payee ?? tx.Description).Trim();
                pattern = pattern.Length > 128 ? pattern[..128] : pattern;
                if (pattern.Length >= 2 && !await db.CategoryRules.AnyAsync(r => r.Pattern == pattern, ct))
                {
                    db.CategoryRules.Add(new CategoryRule { Pattern = pattern, Category = category });
                }
            }

            await db.SaveChangesAsync(ct);
            return Results.NoContent();
        });

        api.MapGet("/categories", async (FinanceDbContext db, CancellationToken ct) =>
        {
            var used = await db.Transactions.AsNoTracking().Where(t => t.Category != null).Select(t => t.Category!).Distinct().ToListAsync(ct);
            return DefaultCategories.Union(used).Order(StringComparer.OrdinalIgnoreCase);
        });

        var rules = api.MapGroup("/category-rules");
        rules.MapGet("/", async (FinanceDbContext db, CancellationToken ct) =>
            await db.CategoryRules.AsNoTracking().OrderByDescending(r => r.Priority).ThenBy(r => r.Pattern).ToListAsync(ct));

        rules.MapPost("/", async (CategoryRuleRequest body, FinanceDbContext db, CancellationToken ct) =>
        {
            var rule = new CategoryRule { Pattern = body.Pattern.Trim(), Category = body.Category.Trim(), Priority = body.Priority };
            db.CategoryRules.Add(rule);
            await db.SaveChangesAsync(ct);
            return Results.Created($"/api/category-rules/{rule.Id}", rule);
        });

        rules.MapDelete("/{id:guid}", async (Guid id, FinanceDbContext db, CancellationToken ct) =>
            await db.CategoryRules.Where(r => r.Id == id).ExecuteDeleteAsync(ct) > 0 ? Results.NoContent() : Results.NotFound());

        rules.MapPost("/apply", async (FinanceDbContext db, CancellationToken ct) =>
        {
            var all = await db.CategoryRules.AsNoTracking().ToListAsync(ct);
            var changed = 0;
            await foreach (var tx in db.Transactions.Where(t => !t.CategoryIsManual).AsAsyncEnumerable().WithCancellation(ct))
            {
                var category = Categorizer.Categorize(tx.Description, tx.Payee, all);
                if (category is not null && category != tx.Category)
                {
                    tx.Category = category;
                    changed++;
                }
            }

            await db.SaveChangesAsync(ct);
            return new { changed };
        });
    }

    /// <summary>
    /// Search. <paramref name="flow"/> ("in" or "out") keeps only what the dashboard's cash flow counts: posted USD
    /// money in (or out) on bank and card accounts, without transfers and card payments. The response then
    /// includes their <c>sum</c>, which matches the chart.
    /// </summary>
    internal static async Task<IResult> SearchAsync(
        FinanceDbContext db,
        Guid? accountId,
        string? search,
        string? category,
        DateOnly? from,
        DateOnly? to,
        string? flow,
        string? sort,
        string? dir,
        int? page,
        int? pageSize,
        CancellationToken ct)
    {
        if (flow is not (null or "" or "in" or "out"))
        {
            return Results.ValidationProblem(new Dictionary<string, string[]> { ["flow"] = ["Use 'in' or 'out'."] });
        }

        if (sort is not (null or "" or "date" or "amount" or "description" or "account" or "category") || dir is not (null or "" or "asc" or "desc"))
        {
            return Results.ValidationProblem(new Dictionary<string, string[]>
            {
                ["sort"] = ["Sort by date, amount, description, account or category, with dir asc or desc."],
            });
        }

        var size = Math.Clamp(pageSize ?? 50, 1, 200);
        var index = Math.Max(1, page ?? 1);
        var query = db.Transactions.AsNoTracking().Where(t => !t.Account!.IsHidden);
        if (accountId is { } aid) query = query.Where(t => t.AccountId == aid);
        if (from is { } f) query = query.Where(t => t.Date >= f);
        if (to is { } tt) query = query.Where(t => t.Date <= tt);
        if (!string.IsNullOrWhiteSpace(category))
        {
            query = category == "Uncategorized" ? query.Where(t => t.Category == null) : query.Where(t => t.Category == category);
        }

        if (flow is "in" or "out")
        {
            query = query.Where(t => t.Currency == "USD" && !t.Pending
                && (t.Account!.Type == AccountType.Checking || t.Account.Type == AccountType.Savings || t.Account.Type == AccountType.CreditCard)
                && (t.Category == null || (t.Category != "Transfer" && t.Category != "Credit Card Payment")));
            query = flow == "in" ? query.Where(t => t.Amount > 0) : query.Where(t => t.Amount < 0);
        }

        if (!string.IsNullOrWhiteSpace(search))
        {
            var term = search.Trim().Replace("\\", "\\\\", StringComparison.Ordinal)
                .Replace("%", "\\%", StringComparison.Ordinal).Replace("_", "\\_", StringComparison.Ordinal);
            var pattern = $"%{term}%";
            query = query.Where(t => EF.Functions.ILike(t.Description, pattern, "\\")
                                     || (t.Payee != null && EF.Functions.ILike(t.Payee, pattern, "\\")));
        }

        var total = await query.CountAsync(ct);

        // Summed in memory (SQLite stores decimals as text); only with flow, where every amount is USD.
        decimal? sum = flow is "in" or "out" ? (await query.Select(t => t.Amount).ToListAsync(ct)).Sum() : null;
        var items = await Sorted(query, sort, dir == "asc")
            .Skip((index - 1) * size).Take(size)
            .Select(t => new
            {
                t.Id, t.Date, t.Amount, t.Currency, t.Description, t.Payee, t.Category, t.Pending,
                t.AccountId, AccountName = t.Account!.Name, Institution = t.Account.Institution,
            })
            .ToListAsync(ct);
        return Results.Ok(new { total, page = index, pageSize = size, sum, items });
    }

    /// <summary>Newest first by default; other sorts fall back to newest first among ties so pages stay stable.</summary>
    private static IQueryable<Transaction> Sorted(IQueryable<Transaction> query, string? sort, bool ascending)
    {
        IOrderedQueryable<Transaction> ordered = sort switch
        {
            // SQLite stores decimals as text, so amounts are compared as numbers.
            "amount" => ascending ? query.OrderBy(t => (double)t.Amount) : query.OrderByDescending(t => (double)t.Amount),
            "description" => ascending ? query.OrderBy(t => t.Payee ?? t.Description) : query.OrderByDescending(t => t.Payee ?? t.Description),
            "account" => ascending ? query.OrderBy(t => t.Account!.Name) : query.OrderByDescending(t => t.Account!.Name),
            "category" => ascending ? query.OrderBy(t => t.Category) : query.OrderByDescending(t => t.Category),
            _ => ascending ? query.OrderBy(t => t.Date).ThenBy(t => t.ImportedAt) : query.OrderByDescending(t => t.Date).ThenByDescending(t => t.ImportedAt),
        };
        return sort is null or "" or "date" ? ordered : ordered.ThenByDescending(t => t.Date).ThenByDescending(t => t.ImportedAt);
    }
}
