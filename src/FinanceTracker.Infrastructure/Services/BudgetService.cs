using FinanceTracker.Core;
using FinanceTracker.Core.Budget;
using FinanceTracker.Core.Domain;
using FinanceTracker.Infrastructure.Data;
using Microsoft.EntityFrameworkCore;

namespace FinanceTracker.Infrastructure.Services;

/// <summary>A budget line with what actually happened. Actual and Average are null when the line isn't linked to transactions.</summary>
public sealed record BudgetLine(
    Guid Id, string Name, BudgetKind Kind, decimal Amount, string? Group, string? Category, string? Match,
    BudgetDueRule DueRule, int? DueDay, string? Note, int SortOrder,
    decimal? Actual, decimal? Average, DateOnly? DueDate, DateOnly? NextDue, int? DaysUntilDue, bool Paid);

public sealed record UnbudgetedSpending(string Category, decimal Actual, decimal? Average);

public sealed record UpcomingBudgetBill(Guid Id, string Name, string? Group, decimal Amount, DateOnly DueDate, int DaysUntilDue, bool Paid);

/// <summary>Checking balance minus the bills due before the next paycheck lands.</summary>
public sealed record SafeToSpend(decimal CheckingBalance, DateOnly NextPayday, IReadOnlyList<UpcomingBudgetBill> Bills, decimal Amount);

public sealed record BudgetSummary(
    string Month, IReadOnlyList<BudgetLine> Items, IReadOnlyList<UnbudgetedSpending> Unbudgeted,
    IReadOnlyList<string> AverageMonths, PaySchedule? Pay, SafeToSpend? SafeToSpend);

public sealed class BudgetService(FinanceDbContext db, SummaryService summary)
{
    /// <summary>Months (before the one shown) averaged into "Average", when the data covers all of them.</summary>
    private const int AverageOver = 3;

    /// <summary>A payment up to this many days before its due date counts as paying it.</summary>
    private const int PaidEarlyDays = 10;

    private static readonly string[] NotSpending = ["Transfer", "Credit Card Payment"];

    private static readonly AccountType[] BankAndCard = [AccountType.Checking, AccountType.Savings, AccountType.CreditCard];

    public async Task<BudgetSummary> GetSummaryAsync(int year, int month, CancellationToken ct)
    {
        var today = summary.Today;
        var monthStart = new DateOnly(year, month, 1);
        var monthEnd = monthStart.AddMonths(1).AddDays(-1);
        var items = await db.BudgetItems.AsNoTracking().OrderBy(i => i.SortOrder).ThenBy(i => i.Name).ToListAsync(ct);

        // Average only over complete months the data fully covers (the first synced month is usually partial).
        var firstDate = await BankAndCardTransactions().MinAsync(t => (DateOnly?)t.Date, ct);
        var currentMonth = new DateOnly(today.Year, today.Month, 1);
        var averageMonths = Enumerable.Range(1, AverageOver).Select(i => monthStart.AddMonths(-i))
            .Where(m => m < currentMonth && firstDate is { } f && f <= m).Order().ToList();

        var from = averageMonths.Count > 0 ? averageMonths[0] : monthStart;
        var paidFrom = today.AddDays(-PaidEarlyDays - 31);
        var start = from < paidFrom ? from : paidFrom;
        var end = monthEnd > today ? monthEnd : today;
        var rows = await BankAndCardTransactions()
            .Where(t => t.Date >= start && t.Date <= end)
            .Select(t => new { t.Id, t.Date, t.Amount, t.Description, t.Payee, t.Category, t.Pending })
            .ToListAsync(ct);
        var posted = rows.Where(r => !r.Pending).Select(r => new BudgetTransaction(r.Id, r.Date, r.Amount, r.Description, r.Payee, r.Category)).ToList();
        var assigned = BudgetActuals.Assign(items, posted, out var unassigned);

        var pay = await GetPayScheduleAsync(today, ct);

        // Pending charges count toward "paid", so a bill paid yesterday isn't still shown as due.
        var all = rows.Select(r => new BudgetTransaction(r.Id, r.Date, r.Amount, r.Description, r.Payee, r.Category)).ToList();

        var lines = items.Select(i =>
        {
            var linked = i.Category is not null || i.Match is not null;
            var txns = assigned[i.Id];
            decimal SumIn(DateOnly m) => Math.Abs(txns.Where(t => t.Date.Year == m.Year && t.Date.Month == m.Month).Sum(t => t.Amount));
            var nextDue = i.Kind == BudgetKind.Expense ? BudgetCalendar.NextDue(i.DueRule, i.DueDay, today, pay) : null;
            var paid = nextDue is { } due && linked
                && all.Any(t => t.Date >= due.AddDays(-PaidEarlyDays) && t.Date <= today && BudgetActuals.Matches(i, t));
            return new BudgetLine(i.Id, i.Name, i.Kind, i.Amount, i.Group, i.Category, i.Match, i.DueRule, i.DueDay, i.Note, i.SortOrder,
                linked ? SumIn(monthStart) : null,
                linked && averageMonths.Count > 0 ? Math.Round(averageMonths.Average(SumIn), 2) : null,
                i.Kind == BudgetKind.Expense ? BudgetCalendar.DueInMonth(i.DueRule, i.DueDay, year, month, pay) : null,
                nextDue, nextDue is { } n ? n.DayNumber - today.DayNumber : null, paid);
        }).ToList();

        var unbudgeted = unassigned
            .Where(t => t.Amount < 0 && !NotSpending.Contains(t.Category, StringComparer.OrdinalIgnoreCase))
            .GroupBy(t => t.Category ?? "Uncategorized")
            .Select(g =>
            {
                decimal SumIn(DateOnly m) => -g.Where(t => t.Date.Year == m.Year && t.Date.Month == m.Month).Sum(t => t.Amount);
                return new UnbudgetedSpending(g.Key, SumIn(monthStart), averageMonths.Count > 0 ? Math.Round(averageMonths.Average(SumIn), 2) : null);
            })
            .Where(u => u.Actual > 0 || u.Average > 0)
            .OrderByDescending(u => Math.Max(u.Actual, u.Average ?? 0)).ToList();

        var safe = pay is null ? null : await GetSafeToSpendAsync(lines, pay, today, ct);
        return new BudgetSummary(monthStart.ToString("yyyy-MM", System.Globalization.CultureInfo.InvariantCulture), lines, unbudgeted,
            averageMonths.Select(m => m.ToString("yyyy-MM", System.Globalization.CultureInfo.InvariantCulture)).ToList(), pay, safe);
    }

    private static UpcomingBudgetBill ToBill(BudgetLine l) =>
        new(l.Id, l.Name, l.Group, l.Amount, l.NextDue!.Value, l.DaysUntilDue ?? 0, l.Paid);

    private async Task<SafeToSpend> GetSafeToSpendAsync(List<BudgetLine> lines, PaySchedule pay, DateOnly today, CancellationToken ct)
    {
        // Summed in memory: SQLite stores decimals as text.
        var checking = (await db.Accounts.AsNoTracking().Where(a => a.Type == AccountType.Checking && !a.IsHidden)
            .Select(a => a.Balance).ToListAsync(ct)).Sum();
        var bills = lines.Where(l => l.Kind == BudgetKind.Expense && l.NextDue is { } d && d < pay.Next)
            .Select(ToBill).OrderBy(b => b.DueDate).ToList();
        return new SafeToSpend(checking, pay.Next, bills, checking - bills.Where(b => !b.Paid).Sum(b => b.Amount));
    }

    /// <summary>Paydays from deposits in the Income category: the payer that deposits most often (pending included).</summary>
    private async Task<PaySchedule?> GetPayScheduleAsync(DateOnly today, CancellationToken ct)
    {
        var since = today.AddDays(-100);
        var deposits = await db.Transactions.AsNoTracking()
            .Where(t => t.Date >= since && t.Amount > 0 && t.Category == "Income"
                        && (t.Account!.Type == AccountType.Checking || t.Account.Type == AccountType.Savings))
            .Select(t => new { t.Date, t.Payee, t.Description })
            .ToListAsync(ct);
        var paychecks = deposits.GroupBy(d => RecurringPayments.MerchantKey(d.Payee ?? d.Description))
            .OrderByDescending(g => g.Count()).FirstOrDefault();
        return paychecks is null ? null : BudgetCalendar.DetectPaydays(paychecks.Select(d => d.Date), today);
    }

    private IQueryable<Transaction> BankAndCardTransactions() =>
        db.Transactions.AsNoTracking().Where(t => t.Currency == "USD" && BankAndCard.Contains(t.Account!.Type));
}
