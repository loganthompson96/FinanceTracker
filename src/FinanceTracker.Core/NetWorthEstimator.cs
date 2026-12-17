using FinanceTracker.Core.Domain;
using FinanceTracker.Core.Loans;

namespace FinanceTracker.Core;

public sealed record EstimateAccount(Guid Id, AccountType Type, decimal Balance, bool IncludePending);

public sealed record EstimateTransaction(Guid AccountId, DateOnly Date, decimal Amount, bool Pending, string? Category);

public sealed record EstimateLoan(decimal Balance, DateOnly AsOf, decimal Apr, decimal Payment, int DueDay);

public sealed record EstimateAsset(decimal Value, DateOnly AsOf, IReadOnlyList<(DateOnly AsOf, decimal Value)> History);

public sealed record NetWorthPoint(DateOnly Date, decimal Assets, decimal Liabilities, decimal NetWorth);

/// <summary>
/// Estimates past net worth from today's balances, for the days before daily snapshots began:
/// <list type="bullet">
/// <item>bank and card accounts: today's balance with every later transaction undone;</item>
/// <item>loans: their payment schedule run backwards;</item>
/// <item>investments and crypto: today's value minus money moved into them since (the bank side of transactions
/// in the Investing category). There's no price history, so market moves don't show;</item>
/// <item>manual assets: the value recorded for that date.</item>
/// </list>
/// Accounts with no history that far back are taken as they are today.
/// </summary>
public static class NetWorthEstimator
{
    public const string InvestingCategory = "Investing";

    public static List<NetWorthPoint> Estimate(
        IReadOnlyList<EstimateAccount> accounts, IReadOnlyList<EstimateTransaction> transactions,
        IReadOnlyList<EstimateLoan> loans, IReadOnlyList<EstimateAsset> assets, DateOnly from, DateOnly to)
    {
        var byId = accounts.ToDictionary(a => a.Id);
        var cashLike = accounts.Where(a => IsBankOrCard(a.Type)).ToList();
        var invested = accounts.Where(a => !IsBankOrCard(a.Type)).ToList();

        // Only transactions already reflected in today's balance can be undone.
        var counted = transactions
            .Where(t => byId.TryGetValue(t.AccountId, out var a) && IsBankOrCard(a.Type) && (!t.Pending || a.IncludePending))
            .ToList();

        var points = new List<NetWorthPoint>();
        for (var day = from; day <= to; day = day.AddDays(1))
        {
            decimal assetsTotal = 0m, liabilities = 0m;
            void Add(decimal amount)
            {
                if (amount >= 0) assetsTotal += amount;
                else liabilities -= amount;
            }

            var d = day;
            var later = counted.Where(t => t.Date > d).ToList();
            foreach (var a in cashLike)
            {
                Add(a.Balance - later.Where(t => t.AccountId == a.Id).Sum(t => t.Amount));
            }

            // Money that went into investments after this day wasn't invested yet (Amount is negative on the bank side).
            var investedSince = -later.Where(t => string.Equals(t.Category, InvestingCategory, StringComparison.OrdinalIgnoreCase)).Sum(t => t.Amount);
            var investedNow = invested.Where(a => a.Balance > 0).Sum(a => a.Balance);
            Add(Math.Max(0m, investedNow - investedSince));
            foreach (var a in invested.Where(a => a.Balance < 0)) Add(a.Balance);

            foreach (var l in loans)
            {
                var balance = d >= l.AsOf
                    ? AmortizationCalculator.ProjectBalance(l.Balance, l.Apr, l.Payment, l.DueDay, l.AsOf, d)
                    : AmortizationCalculator.BalanceBefore(l.Balance, l.Apr, l.Payment, l.DueDay, l.AsOf, d);
                Add(-balance);
            }

            foreach (var m in assets)
            {
                Add(ValueOn(m, d));
            }

            points.Add(new NetWorthPoint(d, assetsTotal, liabilities, assetsTotal - liabilities));
        }

        return points;
    }

    private static decimal ValueOn(EstimateAsset asset, DateOnly day)
    {
        if (day >= asset.AsOf) return asset.Value;
        var known = asset.History.Where(h => h.AsOf <= day).OrderByDescending(h => h.AsOf).FirstOrDefault();
        if (known != default) return known.Value;
        var earliest = asset.History.OrderBy(h => h.AsOf).FirstOrDefault();
        return earliest != default ? earliest.Value : asset.Value;
    }

    private static bool IsBankOrCard(AccountType type) => type is AccountType.Checking or AccountType.Savings or AccountType.CreditCard;
}
