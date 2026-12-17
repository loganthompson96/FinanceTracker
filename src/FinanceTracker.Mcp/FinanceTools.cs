using System.ComponentModel;
using System.Globalization;
using System.Text.Json;
using ModelContextProtocol;
using ModelContextProtocol.Server;

namespace FinanceTracker.Mcp;

/// <summary>Tools returning compact JSON from the local FinanceTracker API. All read-only except categorize_transactions.</summary>
public sealed class FinanceTools(TrackerClient client)
{
    private static readonly JsonSerializerOptions Compact = new() { WriteIndented = false };

    [McpServerTool(Name = "get_overview", ReadOnly = true, Idempotent = true, OpenWorld = false)]
    [Description("Net worth with assets/liabilities breakdown, monthly income vs spending for the last 6 months, this month's top spending categories, upcoming loan payments, upcoming big recurring bills (upcomingBills: rent, insurance, ...), utilities with their average monthly cost, recurring subscriptions with their next expected charge, and the most recent transactions.")]
    public Task<string> GetOverview(CancellationToken ct) => Call("api/dashboard", ct);

    [McpServerTool(Name = "get_net_worth_history", ReadOnly = true, Idempotent = true, OpenWorld = false)]
    [Description("Daily net worth history (assets, liabilities, net worth) for up to the last 2 years, optionally from a start date. Points with estimated=true come before daily snapshots began and are estimated from transactions: investments are held at today's value minus later deposits, so market moves don't show.")]
    public async Task<string> GetNetWorthHistory(
        [Description("Optional start date, yyyy-MM-dd.")] string? from = null,
        CancellationToken ct = default)
    {
        var start = ParseDate(from, nameof(from));
        var dashboard = await client.GetAsync("api/dashboard", ct);
        var history = dashboard.TryGetProperty("history", out var h) ? h.EnumerateArray().ToList() : [];
        if (start is { } s)
        {
            history = history.Where(e => DateOnly.Parse(e.GetProperty("date").GetString()!, CultureInfo.InvariantCulture) >= s).ToList();
        }

        return JsonSerializer.Serialize(history, Compact);
    }

    [McpServerTool(Name = "list_accounts", ReadOnly = true, Idempotent = true, OpenWorld = false)]
    [Description("All accounts (checking, savings, credit cards, brokerage, retirement, crypto, loans, vested stock) with current balances and when they last synced.")]
    public Task<string> ListAccounts(CancellationToken ct) => Call("api/accounts", ct);

    [McpServerTool(Name = "search_transactions", ReadOnly = true, Idempotent = true, OpenWorld = false)]
    [Description("Find individual transactions, newest first. Negative amount = money out. Filters combine. Use list_accounts for account ids and list_categories for category names.")]
    public Task<string> SearchTransactions(
        [Description("Text to match in the description or merchant, e.g. 'amazon'.")] string? search = null,
        [Description("Exact category name, or 'Uncategorized'.")] string? category = null,
        [Description("Account id from list_accounts.")] string? accountId = null,
        [Description("Start date, yyyy-MM-dd.")] string? from = null,
        [Description("End date, yyyy-MM-dd.")] string? to = null,
        [Description("How many to return, 1-200 (default 50).")] int limit = 50,
        [Description("Page number for more results (default 1).")] int page = 1,
        CancellationToken ct = default)
    {
        var query = Query(
            ("search", search), ("category", category), ("accountId", Guid.TryParse(accountId, out var id) ? id.ToString() : null),
            ("from", ParseDate(from, nameof(from))?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)),
            ("to", ParseDate(to, nameof(to))?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)),
            ("pageSize", Math.Clamp(limit, 1, 200).ToString(CultureInfo.InvariantCulture)),
            ("page", Math.Max(1, page).ToString(CultureInfo.InvariantCulture)));
        return Call("api/transactions" + query, ct);
    }

    [McpServerTool(Name = "get_spending", ReadOnly = true, Idempotent = true, OpenWorld = false)]
    [Description("Total spending and income over a date range from bank and credit card accounts, grouped by category, merchant or month. Excludes transfers, credit card payments and pending items. Defaults to the current month by category.")]
    public Task<string> GetSpending(
        [Description("Start date, yyyy-MM-dd (default: first of this month).")] string? from = null,
        [Description("End date, yyyy-MM-dd (default: today).")] string? to = null,
        [Description("'category' (default), 'merchant' or 'month'.")] string groupBy = "category",
        CancellationToken ct = default)
    {
        var group = groupBy.ToLowerInvariant() is "category" or "merchant" or "month" ? groupBy.ToLowerInvariant()
            : throw new McpException("groupBy must be 'category', 'merchant' or 'month'.");
        var query = Query(
            ("from", ParseDate(from, nameof(from))?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)),
            ("to", ParseDate(to, nameof(to))?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)),
            ("groupBy", group));
        return Call("api/insights/spending" + query, ct);
    }

    [McpServerTool(Name = "list_categories", ReadOnly = true, Idempotent = true, OpenWorld = false)]
    [Description("Category names used for transactions.")]
    public Task<string> ListCategories(CancellationToken ct) => Call("api/categories", ct);

    [McpServerTool(Name = "get_investments", ReadOnly = true, Idempotent = true, OpenWorld = false)]
    [Description("Holdings in brokerage, retirement, Coinbase and self-custody wallet accounts (symbol, quantity, price, value, staked ETH equivalent) plus manually entered vested stock.")]
    public Task<string> GetInvestments(CancellationToken ct) => Call("api/investments", ct);

    [McpServerTool(Name = "list_loans", ReadOnly = true, Idempotent = true, OpenWorld = false)]
    [Description("Car and student loans: estimated balance today, APR, monthly payment, next due date, payoff date and total interest remaining.")]
    public Task<string> ListLoans(CancellationToken ct) => Call("api/loans", ct);

    [McpServerTool(Name = "get_debts", ReadOnly = true, Idempotent = true, OpenWorld = false)]
    [Description("Everything owed: total owed, interest per month and monthly payments; credit cards with the APR and monthly payment the user entered (null if not entered), interest per month, payoff estimate and payments made on the card lately; and all debts ranked by APR, highest first. Loan details are in list_loans.")]
    public Task<string> GetDebts(CancellationToken ct) => Call("api/debts", ct);

    [McpServerTool(Name = "get_budget", ReadOnly = true, Idempotent = true, OpenWorld = false)]
    [Description("The user's monthly budget: each line's planned amount, the actual amount that month and the average of recent full months (null when the line isn't linked to transactions), due dates and whether the next one looks paid; spending outside the budget by category; the pay schedule; and how much is safe to spend before the next payday.")]
    public Task<string> GetBudget(
        [Description("Month, yyyy-MM (default: this month).")] string? month = null,
        CancellationToken ct = default)
    {
        if (month is not null && !DateOnly.TryParseExact(month + "-01", "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out _))
        {
            throw new McpException("month must be yyyy-MM.");
        }

        return Call(month is null ? "api/budget" : $"api/budget?month={month}", ct);
    }

    [McpServerTool(Name = "get_loan_payoff", ReadOnly = true, Idempotent = true, OpenWorld = false)]
    [Description("Amortization for one loan, optionally with an extra monthly payment, showing payoff date, interest and months saved versus the current plan. Use list_loans for ids.")]
    public Task<string> GetLoanPayoff(
        [Description("Loan id from list_loans.")] string loanId,
        [Description("Extra amount paid each month on top of the regular payment (default 0).")] decimal extraMonthly = 0,
        CancellationToken ct = default)
    {
        if (!Guid.TryParse(loanId, out var id))
        {
            throw new McpException("loanId must be an id from list_loans.");
        }

        if (extraMonthly is < 0 or > 1_000_000)
        {
            throw new McpException("extraMonthly must be between 0 and 1,000,000.");
        }

        return Call($"api/loans/{id}/schedule" + Query(("extra", extraMonthly.ToString(CultureInfo.InvariantCulture))), ct);
    }

    [McpServerTool(Name = "list_transactions_to_categorize", ReadOnly = true, Idempotent = true, OpenWorld = false)]
    [Description("Checking, savings and credit card transactions to categorize (never crypto or investment ones), newest first, plus the list of allowed category names. By default only uncategorized ones; set include_categorized to also review categories set by rules or earlier by Claude (categories the user set themselves are never included).")]
    public Task<string> ListTransactionsToCategorize(
        [Description("Also return transactions that already have a category from rules or Claude (default false).")] bool includeCategorized = false,
        [Description("Start date, yyyy-MM-dd.")] string? from = null,
        [Description("End date, yyyy-MM-dd.")] string? to = null,
        [Description("How many to return, 1-200 (default 100). 'total' in the result says how many match.")] int limit = 100,
        CancellationToken ct = default)
    {
        var query = Query(
            ("includeCategorized", includeCategorized ? "true" : null),
            ("from", ParseDate(from, nameof(from))?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)),
            ("to", ParseDate(to, nameof(to))?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)),
            ("limit", Math.Clamp(limit, 1, 200).ToString(CultureInfo.InvariantCulture)));
        return Call("api/categorize/transactions" + query, ct);
    }

    [McpServerTool(Name = "categorize_transactions", ReadOnly = false, Destructive = false, Idempotent = true, OpenWorld = false)]
    [Description("Set categories on checking, savings or credit card transactions (up to 200 per call). Only the category changes. Use exact names from list_transactions_to_categorize's 'categories'. Transfers between the user's own accounts are 'Transfer'; paying a credit card bill is 'Credit Card Payment'. Categories the user set themselves are never overwritten; the result lists anything skipped and why.")]
    public async Task<string> CategorizeTransactions(
        [Description("The changes: [{\"transactionId\": \"...\", \"category\": \"Groceries\"}, ...]")] CategoryChange[] items,
        [Description("Also add a rule per merchant so future transactions from it are categorized automatically (default false). Only use for merchants that clearly always mean one category.")] bool createRules = false,
        CancellationToken ct = default)
    {
        if (items is not { Length: > 0 and <= 200 })
        {
            throw new McpException("Send between 1 and 200 items.");
        }

        try
        {
            var json = await client.PostAsync("api/categorize", new { items, createRules }, ct);
            return JsonSerializer.Serialize(json, Compact);
        }
        catch (TrackerException ex)
        {
            throw new McpException(ex.Message);
        }
    }

    public sealed record CategoryChange(
        [property: Description("Transaction id from list_transactions_to_categorize.")] Guid TransactionId,
        [property: Description("Category name.")] string Category);

    private async Task<string> Call(string path, CancellationToken ct)
    {
        try
        {
            var json = await client.GetAsync(path, ct);
            return JsonSerializer.Serialize(json, Compact);
        }
        catch (TrackerException ex)
        {
            throw new McpException(ex.Message);
        }
    }

    private static DateOnly? ParseDate(string? value, string name) =>
        string.IsNullOrWhiteSpace(value) ? null
        : DateOnly.TryParseExact(value.Trim(), "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var d) ? d
        : throw new McpException($"{name} must be a date like 2026-01-31.");

    private static string Query(params (string Key, string? Value)[] parts)
    {
        var present = parts.Where(p => !string.IsNullOrWhiteSpace(p.Value)).Select(p => $"{p.Key}={Uri.EscapeDataString(p.Value!)}").ToList();
        return present.Count == 0 ? string.Empty : "?" + string.Join('&', present);
    }
}
