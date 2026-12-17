using FinanceTracker.Core;
using FinanceTracker.Core.Domain;
using FinanceTracker.Infrastructure.Data;
using FinanceTracker.Infrastructure.Services;
using Microsoft.EntityFrameworkCore;

namespace FinanceTracker.Api.Endpoints;

/// <summary>A point on the net worth chart. Estimated points are worked out from transactions, not recorded.</summary>
public sealed record HistoryPoint(DateOnly Date, decimal Assets, decimal Liabilities, decimal NetWorth, bool Estimated);

public static class DashboardEndpoints
{
    /// <summary>Recurring bills (not utilities or subscriptions, which have their own lists) at least this big are shown with upcoming loan payments.</summary>
    private const decimal BigBillThreshold = 100m;

    public static void MapDashboardEndpoints(this RouteGroupBuilder api)
    {
        api.MapGet("/dashboard", GetAsync);
    }

    internal static async Task<object> GetAsync(FinanceDbContext db, SummaryService summary, CancellationToken ct)
    {
        {
            var netWorth = await summary.GetNetWorthAsync(ct);
            var today = summary.Today;

            var history = await db.NetWorthSnapshots.AsNoTracking()
                .Where(s => s.Date >= today.AddYears(-2)).OrderBy(s => s.Date)
                .Select(s => new HistoryPoint(s.Date, s.Assets, s.Liabilities, s.NetWorth, false)).ToListAsync(ct);

            // Before the first daily snapshot, fill in an estimate worked out from transactions.
            var firstSnapshot = history.Count > 0 ? history[0].Date : today.AddDays(1);
            var maxDays = firstSnapshot.DayNumber - today.AddYears(-2).DayNumber;
            var estimated = await summary.EstimateHistoryAsync(firstSnapshot, maxDays, ct);
            history.InsertRange(0, estimated.Select(p => new HistoryPoint(p.Date, p.Assets, p.Liabilities, p.NetWorth, true)));

            var loans = await db.Loans.AsNoTracking().ToListAsync(ct);
            var upcoming = loans.Select(l => summary.GetLoanStatus(l))
                .Select(s => new
                {
                    s.Loan.Id,
                    s.Loan.Name,
                    s.Loan.Kind,
                    Amount = s.Loan.MonthlyPayment + s.Loan.ExtraMonthlyPayment,
                    DueDate = s.Schedule.NextDueDate,
                    s.Schedule.DaysUntilDue,
                    s.EstimatedBalance,
                })
                .OrderBy(u => u.DueDate).ToList();

            var recent = await db.Transactions.AsNoTracking().Include(t => t.Account)
                .OrderByDescending(t => t.Date).ThenByDescending(t => t.ImportedAt).Take(12)
                .Select(t => new { t.Id, t.Date, t.Amount, t.Currency, t.Description, t.Category, t.Pending, Account = t.Account!.Name })
                .ToListAsync(ct);

            // Cash flow over the last 6 months from bank + card accounts (USD only), excluding transfers.
            var since = new DateOnly(today.Year, today.Month, 1).AddMonths(-5);
            var flowRows = await db.Transactions.AsNoTracking()
                .Where(t => t.Date >= since && t.Currency == "USD" && !t.Pending
                            && (t.Account!.Type == AccountType.Checking || t.Account.Type == AccountType.Savings || t.Account.Type == AccountType.CreditCard)
                            && (t.Category == null || (t.Category != "Transfer" && t.Category != "Credit Card Payment")))
                .Select(t => new { t.Date, t.Amount, t.Category })
                .ToListAsync(ct);
            var cashFlow = Enumerable.Range(0, 6).Select(i => since.AddMonths(i)).Select(month =>
            {
                var rows = flowRows.Where(r => r.Date.Year == month.Year && r.Date.Month == month.Month).ToList();
                return new
                {
                    Month = month.ToString("yyyy-MM", System.Globalization.CultureInfo.InvariantCulture),
                    Income = rows.Where(r => r.Amount > 0).Sum(r => r.Amount),
                    Spending = -rows.Where(r => r.Amount < 0).Sum(r => r.Amount),
                };
            }).ToList();

            var monthStart = new DateOnly(today.Year, today.Month, 1);
            var topCategories = flowRows.Where(r => r.Date >= monthStart && r.Amount < 0)
                .GroupBy(r => r.Category ?? "Uncategorized")
                .Select(g => new { Category = g.Key, Amount = -g.Sum(r => r.Amount) })
                .OrderByDescending(c => c.Amount).Take(6).ToList();

            // Bills and subscriptions that recur monthly, estimated from the last few months of bank + card spending.
            var billsSince = today.AddDays(-120);
            var spending = await db.Transactions.AsNoTracking()
                .Where(t => t.Date >= billsSince && t.Amount < 0 && t.Currency == "USD" && !t.Pending && t.Category != null
                            && (t.Account!.Type == AccountType.Checking || t.Account.Type == AccountType.Savings || t.Account.Type == AccountType.CreditCard))
                .Select(t => new { t.Date, t.Amount, t.Payee, t.Description, t.Category })
                .ToListAsync(ct);
            var recurring = RecurringPayments.Detect(
                spending.Select(t => new SpendingItem(t.Date, t.Amount, t.Payee ?? t.Description, t.Category!)), today);
            var subscriptions = recurring.Where(r => r.Category == RecurringPayments.SubscriptionsCategory).ToList();
            var utilities = recurring.Where(r => r.Category == RecurringPayments.UtilitiesCategory).ToList();
            var upcomingBills = recurring.Where(r => !RecurringPayments.RecurringByNature.Contains(r.Category) && r.Amount >= BigBillThreshold).ToList();

            var lastSync = await db.Credentials.AsNoTracking().Select(c => new { c.Kind, c.LastSyncAt, c.LastSyncError }).ToListAsync(ct);

            return new { netWorth, history, upcoming, upcomingBills, utilities, subscriptions, recent, cashFlow, topCategories, lastSync };
        }
    }
}
