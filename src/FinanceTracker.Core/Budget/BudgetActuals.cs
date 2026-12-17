using FinanceTracker.Core.Domain;

namespace FinanceTracker.Core.Budget;

/// <summary>A bank or card transaction, as seen by the budget.</summary>
public sealed record BudgetTransaction(Guid Id, DateOnly Date, decimal Amount, string Description, string? Payee, string? Category);

public static class BudgetActuals
{
    /// <summary>
    /// Gives each transaction to the first budget line it matches (money in for income lines, money out for
    /// expenses), so nothing is counted twice. Lines that name a merchant are tried before category-only lines,
    /// so "Gas [Utilities: Northwind]" wins over a broad "[Utilities]" line. Lines with neither get nothing.
    /// </summary>
    public static Dictionary<Guid, List<BudgetTransaction>> Assign(
        IEnumerable<BudgetItem> items, IEnumerable<BudgetTransaction> transactions, out List<BudgetTransaction> unassigned)
    {
        var ordered = items.Where(i => i.Category is not null || i.Match is not null)
            .OrderBy(i => i.Match is not null && i.Category is not null ? 0 : i.Match is not null ? 1 : 2)
            .ThenBy(i => i.SortOrder).ToList();
        var result = items.ToDictionary(i => i.Id, _ => new List<BudgetTransaction>());
        unassigned = [];
        foreach (var t in transactions)
        {
            var item = ordered.FirstOrDefault(i => Matches(i, t));
            if (item is null) unassigned.Add(t);
            else result[item.Id].Add(t);
        }

        return result;
    }

    public static bool Matches(BudgetItem item, BudgetTransaction t) =>
        (item.Kind == BudgetKind.Income ? t.Amount > 0 : t.Amount < 0)
        && (item.Category is not null || item.Match is not null)
        && (item.Category is null || string.Equals(item.Category, t.Category, StringComparison.OrdinalIgnoreCase))
        && (item.Match is null
            || t.Description.Contains(item.Match, StringComparison.OrdinalIgnoreCase)
            || (t.Payee?.Contains(item.Match, StringComparison.OrdinalIgnoreCase) ?? false));
}
