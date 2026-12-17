using FinanceTracker.Core.Domain;

namespace FinanceTracker.Core;

public static class Categorizer
{
    /// <summary>Returns the category of the highest-priority rule matching the payee or description.</summary>
    public static string? Categorize(string description, string? payee, IEnumerable<CategoryRule> rules)
    {
        foreach (var rule in rules.OrderByDescending(r => r.Priority).ThenByDescending(r => r.Pattern.Length))
        {
            if (string.IsNullOrWhiteSpace(rule.Pattern))
            {
                continue;
            }

            if ((payee?.Contains(rule.Pattern, StringComparison.OrdinalIgnoreCase) ?? false)
                || description.Contains(rule.Pattern, StringComparison.OrdinalIgnoreCase))
            {
                return rule.Category;
            }
        }

        return null;
    }
}
