using System.ComponentModel.DataAnnotations;
using System.Globalization;
using FinanceTracker.Core.Budget;
using FinanceTracker.Core.Domain;
using FinanceTracker.Infrastructure.Data;
using FinanceTracker.Infrastructure.Services;
using Microsoft.EntityFrameworkCore;

namespace FinanceTracker.Api.Endpoints;

public sealed record BudgetItemRequest
{
    [Required, StringLength(120, MinimumLength = 1)] public required string Name { get; init; }
    public BudgetKind Kind { get; init; }
    [Range(0, 10_000_000)] public decimal Amount { get; init; }
    [StringLength(60)] public string? Group { get; init; }
    [StringLength(60)] public string? Category { get; init; }
    [StringLength(120)] public string? Match { get; init; }
    public BudgetDueRule DueRule { get; init; }
    [Range(1, 31)] public int? DueDay { get; init; }
    [StringLength(500)] public string? Note { get; init; }
}

public sealed record BudgetTextRequest
{
    [Required, StringLength(20_000, MinimumLength = 1)] public required string Text { get; init; }

    /// <summary>Delete the current budget first (otherwise the lines are added to it).</summary>
    public bool Replace { get; init; }
}

public static class BudgetEndpoints
{
    public static void MapBudgetEndpoints(this RouteGroupBuilder api)
    {
        var group = api.MapGroup("/budget");

        group.MapGet("/", async (string? month, BudgetService budget, SummaryService summary, CancellationToken ct) =>
        {
            var today = summary.Today;
            if (month is null) return Results.Ok(await budget.GetSummaryAsync(today.Year, today.Month, ct));
            return DateOnly.TryParseExact(month + "-01", "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var m)
                ? Results.Ok(await budget.GetSummaryAsync(m.Year, m.Month, ct))
                : Results.ValidationProblem(new Dictionary<string, string[]> { ["month"] = ["Use yyyy-MM."] });
        });

        group.MapPost("/items", async (BudgetItemRequest body, FinanceDbContext db, CancellationToken ct) =>
        {
            if (Invalid(body) is { } problem) return problem;
            var item = new BudgetItem { Name = body.Name };
            Apply(item, body);
            item.SortOrder = (await db.BudgetItems.MaxAsync(i => (int?)i.SortOrder, ct) ?? 0) + 1;
            db.BudgetItems.Add(item);
            await db.SaveChangesAsync(ct);
            return Results.Created($"/api/budget/items/{item.Id}", item);
        });

        group.MapPut("/items/{id:guid}", async (Guid id, BudgetItemRequest body, FinanceDbContext db, CancellationToken ct) =>
        {
            if (Invalid(body) is { } problem) return problem;
            var item = await db.BudgetItems.FindAsync([id], ct);
            if (item is null) return Results.NotFound();
            Apply(item, body);
            await db.SaveChangesAsync(ct);
            return Results.Ok(item);
        });

        group.MapDelete("/items/{id:guid}", async (Guid id, FinanceDbContext db, CancellationToken ct) =>
            await db.BudgetItems.Where(i => i.Id == id).ExecuteDeleteAsync(ct) == 0 ? Results.NotFound() : Results.NoContent());

        // Preview what pasted text would become, without saving.
        group.MapPost("/parse", async (BudgetTextRequest body, FinanceDbContext db, CancellationToken ct) =>
            Results.Ok(BudgetText.Parse(body.Text, await CategoriesAsync(db, ct))));

        group.MapPost("/import", async (BudgetTextRequest body, FinanceDbContext db, CancellationToken ct) =>
        {
            var parsed = BudgetText.Parse(body.Text, await CategoriesAsync(db, ct));
            if (parsed.Items.Count == 0)
            {
                return Results.ValidationProblem(new Dictionary<string, string[]> { ["text"] = ["No budget lines found.", .. parsed.Warnings] });
            }

            await using var tx = await db.Database.BeginTransactionAsync(ct);
            if (body.Replace) await db.BudgetItems.ExecuteDeleteAsync(ct);
            var order = (await db.BudgetItems.MaxAsync(i => (int?)i.SortOrder, ct) ?? 0) + 1;
            foreach (var p in parsed.Items)
            {
                db.BudgetItems.Add(new BudgetItem
                {
                    Name = Truncate(p.Name, 120)!, Kind = p.Kind, Amount = p.Amount, Group = Truncate(p.Group, 60),
                    Category = p.Category, Match = Truncate(p.Match, 120), DueRule = p.DueRule, DueDay = p.DueDay,
                    Note = Truncate(p.Note, 500), SortOrder = order++,
                });
            }

            await db.SaveChangesAsync(ct);
            await tx.CommitAsync(ct);
            return Results.Ok(new { Imported = parsed.Items.Count, parsed.Warnings });
        });
    }

    private static IResult? Invalid(BudgetItemRequest body) =>
        body.DueRule == BudgetDueRule.DayOfMonth && body.DueDay is null
            ? Results.ValidationProblem(new Dictionary<string, string[]> { ["dueDay"] = ["Pick the day of the month it's due."] })
            : null;

    private static void Apply(BudgetItem item, BudgetItemRequest body)
    {
        item.Name = body.Name.Trim();
        item.Kind = body.Kind;
        item.Amount = body.Amount;
        item.Group = Clean(body.Group);
        item.Category = Clean(body.Category);
        item.Match = Clean(body.Match);
        item.DueRule = body.Kind == BudgetKind.Expense ? body.DueRule : BudgetDueRule.None;
        item.DueDay = item.DueRule == BudgetDueRule.DayOfMonth ? body.DueDay : null;
        item.Note = Clean(body.Note);
    }

    private static string? Clean(string? s) => string.IsNullOrWhiteSpace(s) ? null : s.Trim();

    private static string? Truncate(string? s, int max) => s is null || s.Length <= max ? s : s[..max];

    private static async Task<List<string>> CategoriesAsync(FinanceDbContext db, CancellationToken ct)
    {
        var used = await db.Transactions.AsNoTracking().Where(t => t.Category != null).Select(t => t.Category!).Distinct().ToListAsync(ct);
        return TransactionEndpoints.DefaultCategories.Union(used, StringComparer.OrdinalIgnoreCase).ToList();
    }
}
