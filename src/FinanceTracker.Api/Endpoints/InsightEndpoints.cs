using System.Globalization;
using FinanceTracker.Api.Security;
using FinanceTracker.Core.Domain;
using FinanceTracker.Infrastructure.Data;
using FinanceTracker.Infrastructure.Services;
using Microsoft.EntityFrameworkCore;

namespace FinanceTracker.Api.Endpoints;

public static class InsightEndpoints
{
    public static void MapInsightEndpoints(this RouteGroupBuilder api)
    {
        // Spending and income from bank + credit card accounts, excluding transfers and card payments
        // (the same rules as the dashboard's cash-flow chart).
        api.MapGet("/insights/spending", async (DateOnly? from, DateOnly? to, string? groupBy, FinanceDbContext db, SummaryService summary, CancellationToken ct) =>
        {
            try
            {
                return Results.Ok(await SpendingAsync(from, to, groupBy, db, summary, ct));
            }
            catch (ArgumentException ex)
            {
                return Results.BadRequest(new { title = ex.Message });
            }
        });

        // Settings: turn Claude (MCP) access on/off. Session-only: the MCP token can't call these.
        var mcp = api.MapGroup("/mcp-access");
        mcp.MapGet("/", async (FinanceDbContext db, FinanceTracker.Api.Chat.ClaudeCodeChat chat, CancellationToken ct) =>
        {
            var created = await McpAccess.CreatedAtAsync(db, ct);
            return new
            {
                Supported = McpAccess.IsSupported,
                Enabled = created is not null,
                CreatedAt = created,
                TokenValid = created is not null && await McpAccess.KeychainTokenValidAsync(db, ct),
                RegisterCommand = McpAccess.IsSupported ? chat.McpAddCommand : null,
            };
        });
        mcp.MapPost("/", async (FinanceDbContext db, CancellationToken ct) =>
        {
            if (!OperatingSystem.IsMacOS())
            {
                return Results.Problem("Claude access needs the macOS Keychain.", statusCode: StatusCodes.Status501NotImplemented);
            }

            try
            {
                await McpAccess.EnableAsync(db, ct);
            }
            catch (InvalidOperationException ex)
            {
                return Results.Problem(ex.Message, statusCode: StatusCodes.Status500InternalServerError);
            }

            return Results.NoContent();
        });
        mcp.MapDelete("/", async (FinanceDbContext db, CancellationToken ct) =>
        {
            if (OperatingSystem.IsMacOS())
            {
                await McpAccess.DisableAsync(db, ct);
            }

            return Results.NoContent();
        });
    }

    /// <summary>
    /// Spending and income from bank + credit card accounts, excluding transfers and card payments
    /// (the same rules as the dashboard's cash-flow chart).
    /// </summary>
    internal static async Task<object> SpendingAsync(DateOnly? from, DateOnly? to, string? groupBy, FinanceDbContext db, SummaryService summary, CancellationToken ct)
    {
        var end = to ?? summary.Today;
        var start = from ?? new DateOnly(end.Year, end.Month, 1);
        if (start > end)
        {
            throw new ArgumentException("'from' must be on or before 'to'.");
        }

        var mode = (groupBy ?? "category").ToLowerInvariant();
        if (mode is not ("category" or "merchant" or "month"))
        {
            throw new ArgumentException("groupBy must be 'category', 'merchant' or 'month'.");
        }

        var rows = await db.Transactions.AsNoTracking()
            .Where(t => t.Date >= start && t.Date <= end && t.Currency == "USD" && !t.Pending && !t.Account!.IsHidden
                        && (t.Account.Type == AccountType.Checking || t.Account.Type == AccountType.Savings || t.Account.Type == AccountType.CreditCard)
                        && (t.Category == null || (t.Category != "Transfer" && t.Category != "Credit Card Payment")))
            .Select(t => new { t.Date, t.Amount, t.Category, Merchant = t.Payee ?? t.Description })
            .ToListAsync(ct);

        var groups = rows
            .GroupBy(r => mode switch
            {
                "month" => r.Date.ToString("yyyy-MM", CultureInfo.InvariantCulture),
                "merchant" => r.Merchant,
                _ => r.Category ?? "Uncategorized",
            })
            .Select(g => new
            {
                Name = g.Key,
                Spending = -g.Where(r => r.Amount < 0).Sum(r => r.Amount),
                Income = g.Where(r => r.Amount > 0).Sum(r => r.Amount),
                Transactions = g.Count(),
            })
            .OrderByDescending(g => g.Spending)
            .ToList();

        return new
        {
            From = start,
            To = end,
            GroupBy = mode,
            TotalSpending = groups.Sum(g => g.Spending),
            TotalIncome = groups.Sum(g => g.Income),
            Groups = groups.Take(100).ToList(),
            Note = "Bank and credit card accounts only; transfers and credit card payments are excluded. Pending transactions are excluded.",
        };
    }
}
