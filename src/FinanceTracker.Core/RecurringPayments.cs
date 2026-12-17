namespace FinanceTracker.Core;

/// <summary>A money-out bank or card transaction, as seen by <see cref="RecurringPayments"/>.</summary>
public sealed record SpendingItem(DateOnly Date, decimal Amount, string Merchant, string Category);

/// <summary>
/// A payment expected to come around again, estimated from past charges. <see cref="Amount"/> is the latest
/// charge; <see cref="AverageAmount"/> averages every charge seen, which suits bills that vary like utilities.
/// </summary>
public sealed record RecurringPayment(
    string Name, string Category, decimal Amount, decimal AverageAmount,
    DateOnly LastDate, DateOnly NextDate, int DaysUntilDue, int Occurrences);

/// <summary>
/// Finds monthly bills (rent, insurance, utilities, subscriptions, ...) in transaction history: the same merchant
/// and category charged about once a month. Loans have their own schedule and are not included here.
/// </summary>
public static class RecurringPayments
{
    public const string SubscriptionsCategory = "Subscriptions";
    public const string UtilitiesCategory = "Utilities";

    /// <summary>Categories that are not bills: moving money around, debt you track as a loan, and money in.</summary>
    public static readonly IReadOnlySet<string> NotBills = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
    {
        "Transfer", "Credit Card Payment", "Loan Payment", "Investing", "Income",
    };

    /// <summary>
    /// Categories that recur by nature: one charge is enough, and billing dates may drift (a utility billed
    /// on the 29th one month and the 4th of the month after) without breaking the pattern.
    /// </summary>
    public static readonly IReadOnlySet<string> RecurringByNature = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
    {
        SubscriptionsCategory, UtilitiesCategory,
    };

    // Monthly, with slack for weekends, bank posting delays and bills that are paid a little early or late.
    private const int MinDaysApart = 24;
    private const int MaxDaysApart = 38;

    /// <summary>A charge expected this many days ago that has not shown up yet still counts as upcoming.</summary>
    private const int GraceDays = 10;

    /// <summary>Merchant keys at least this long merge when one starts with the other ("northwin" / "northwind").</summary>
    private const int MinPrefixLength = 5;

    public static List<RecurringPayment> Detect(IEnumerable<SpendingItem> items, DateOnly today)
    {
        var result = new List<RecurringPayment>();
        var bills = items.Where(i => i.Amount < 0 && !NotBills.Contains(i.Category)).ToList();
        foreach (var byCategory in bills.GroupBy(i => i.Category, StringComparer.OrdinalIgnoreCase))
        {
            var keys = CanonicalKeys(byCategory.Select(i => MerchantKey(i.Merchant)));
            foreach (var group in byCategory.GroupBy(i => keys[MerchantKey(i.Merchant)]))
            {
                if (group.Key.Length == 0) continue;
                var charges = group.OrderBy(i => i.Date).ToList();
                var last = charges[^1];

                if (!RecurringByNature.Contains(last.Category))
                {
                    if (charges.Count < 2) continue;
                    if (!charges.Zip(charges.Skip(1)).All(p => p.Second.Date.DayNumber - p.First.Date.DayNumber is >= MinDaysApart and <= MaxDaysApart)) continue;
                }

                var next = last.Date.AddMonths(1);
                if (next.DayNumber < today.DayNumber - GraceDays) continue; // a month was skipped: likely cancelled

                // The usual name; when every charge reads differently (rent with a new reference each month), the first word.
                var names = charges.GroupBy(c => c.Merchant.Trim(), StringComparer.OrdinalIgnoreCase)
                    .OrderByDescending(g => g.Count()).ThenByDescending(g => g.Max(c => c.Date)).ToList();
                var name = names.Count == 1 || names[0].Count() > 1 ? names[0].Key : Capitalize(group.Key);
                var average = Math.Round(-charges.Average(c => c.Amount), 2);
                result.Add(new RecurringPayment(name, last.Category, -last.Amount, average, last.Date, next,
                    next.DayNumber - today.DayNumber, charges.Count));
            }
        }

        return result.OrderBy(r => r.NextDate).ThenByDescending(r => r.Amount).ToList();
    }

    /// <summary>
    /// The merchant's first word, so "Amazon Prime" and "Amazon Prime Membership", or rent payments whose
    /// payee carries a different reference each month, land in the same group.
    /// </summary>
    public static string MerchantKey(string merchant)
    {
        var word = merchant.Split([' ', '*', '.', '-', '/'], StringSplitOptions.RemoveEmptyEntries).FirstOrDefault() ?? "";
        return new string(word.Where(char.IsLetterOrDigit).ToArray()).ToLowerInvariant();
    }

    /// <summary>Maps each key to the shortest key it starts with, since bank descriptors are often cut short.</summary>
    private static Dictionary<string, string> CanonicalKeys(IEnumerable<string> keys)
    {
        var map = new Dictionary<string, string>();
        foreach (var key in keys.Distinct().OrderBy(k => k.Length))
        {
            map[key] = key.Length >= MinPrefixLength
                ? map.Values.Distinct().FirstOrDefault(k => k.Length >= MinPrefixLength && key.StartsWith(k, StringComparison.Ordinal)) ?? key
                : key;
        }

        return map;
    }

    private static string Capitalize(string s) => s.Length == 0 ? s : char.ToUpperInvariant(s[0]) + s[1..];
}
