using System.Globalization;
using System.Text.RegularExpressions;
using FinanceTracker.Core.Domain;

namespace FinanceTracker.Core.Budget;

/// <summary>A budget line read from pasted text, before it is saved.</summary>
public sealed record ParsedBudgetItem(
    string Name, BudgetKind Kind, decimal Amount, string? Group, string? Category, string? Match,
    BudgetDueRule DueRule, int? DueDay, string? Note);

public sealed record BudgetParseResult(IReadOnlyList<ParsedBudgetItem> Items, IReadOnlyList<string> Warnings);

/// <summary>
/// Reads a budget written as plain text, the way people jot one down:
/// <code>
/// Income:
/// Salary = 3800
///
/// Bills:
/// Rent = 1850 [Housing]
/// Utilities = 200
/// Food = 0 (paid from savings)
///
/// Utilities:          (a section named after a bill breaks it down into a group)
/// WiFi $40 [Utilities: Netcom]
///
/// Due dates:
/// Rent due end of month
/// Car due the 17th
/// Partner car due day after payday
/// </code>
/// An optional <c>[...]</c> at the end of a line links it to transactions: <c>[Category]</c>,
/// <c>[Category: text in the description]</c>, <c>[match: text]</c> and <c>[group: name]</c>, separated by <c>;</c>.
/// "Total" lines and lines starting with "=" are skipped.
/// </summary>
public static partial class BudgetText
{
    public static BudgetParseResult Parse(string text, IEnumerable<string> knownCategories)
    {
        var categories = knownCategories.ToDictionary(c => c, c => c, StringComparer.OrdinalIgnoreCase);
        var warnings = new List<string>();
        var items = new List<Item>();
        var dueLines = new List<(string Name, string Rule, int Line)>();
        var section = Section.Expense;
        string? groupName = null;

        var lines = text.Replace("\r", "", StringComparison.Ordinal).Split('\n');
        for (var n = 0; n < lines.Length; n++)
        {
            var line = lines[n].Trim();
            if (line.Length == 0 || line.StartsWith('=') || line.StartsWith("total", StringComparison.OrdinalIgnoreCase)) continue;

            if (line.EndsWith(':'))
            {
                var title = line[..^1].Trim();
                groupName = null;
                if (title.Contains("due", StringComparison.OrdinalIgnoreCase)) section = Section.Due;
                else if (title.Contains("income", StringComparison.OrdinalIgnoreCase)) section = Section.Income;
                else if (title.Contains("bill", StringComparison.OrdinalIgnoreCase) || title.Contains("expense", StringComparison.OrdinalIgnoreCase)
                         || title.Contains("spending", StringComparison.OrdinalIgnoreCase)) section = Section.Expense;
                else
                {
                    // A breakdown of one line, e.g. "Utilities:" after "Utilities = 200": its lines replace that one.
                    section = Section.Expense;
                    groupName = title;
                    items.RemoveAll(i => i.Kind == BudgetKind.Expense && i.Group is null && Same(i.Name, title));
                }

                continue;
            }

            if (section == Section.Due)
            {
                var due = DueLine().Match(line);
                if (due.Success) dueLines.Add((due.Groups["name"].Value.Trim(), due.Groups["rule"].Value.Trim(), n + 1));
                else warnings.Add($"Line {n + 1}: couldn't read a due date in \"{line}\".");
                continue;
            }

            var hint = HintPart().Match(line);
            var body = hint.Success ? line[..hint.Index].Trim() : line;
            var m = ItemLine().Match(body);
            if (!m.Success)
            {
                warnings.Add($"Line {n + 1}: couldn't read an amount in \"{line}\".");
                continue;
            }

            var item = new Item
            {
                Name = m.Groups["name"].Value.Trim(),
                Kind = section == Section.Income ? BudgetKind.Income : BudgetKind.Expense,
                Amount = decimal.Parse(m.Groups["amount"].Value.Replace(",", "", StringComparison.Ordinal), CultureInfo.InvariantCulture),
                Group = groupName,
                Note = m.Groups["note"].Success ? m.Groups["note"].Value.Trim() : null,
            };
            if (hint.Success) ApplyHint(item, hint.Groups["hint"].Value, categories, warnings, n + 1);
            items.Add(item);
        }

        foreach (var (name, rule, line) in dueLines)
        {
            var target = BestMatch(name, items.Where(i => i.Kind == BudgetKind.Expense));
            if (target is null)
            {
                warnings.Add($"Line {line}: no budget line matches \"{name}\".");
                continue;
            }

            if (!TryParseDue(rule, out var dueRule, out var day))
            {
                warnings.Add($"Line {line}: couldn't read \"{rule}\" as a due date. Try \"the 17th\", \"end of month\" or \"day after payday\".");
                continue;
            }

            target.DueRule = dueRule;
            target.DueDay = day;
        }

        return new BudgetParseResult(
            items.Select(i => new ParsedBudgetItem(i.Name, i.Kind, i.Amount, i.Group, i.Category, i.Match, i.DueRule, i.DueDay, i.Note)).ToList(),
            warnings);
    }

    public static bool TryParseDue(string rule, out BudgetDueRule dueRule, out int? day)
    {
        day = null;
        var r = rule.ToLowerInvariant();
        if (r.Contains("payday", StringComparison.Ordinal) || r.Contains("pay day", StringComparison.Ordinal))
        {
            dueRule = BudgetDueRule.DayAfterPayday;
            return true;
        }

        if (r.Contains("end of", StringComparison.Ordinal) || r.Contains("last day", StringComparison.Ordinal))
        {
            dueRule = BudgetDueRule.EndOfMonth;
            return true;
        }

        var number = DayNumber().Match(r);
        if (number.Success && int.Parse(number.Value, CultureInfo.InvariantCulture) is >= 1 and <= 31 and var d)
        {
            dueRule = BudgetDueRule.DayOfMonth;
            day = d;
            return true;
        }

        dueRule = BudgetDueRule.None;
        return false;
    }

    /// <summary>
    /// The line whose name shares the most words with <paramref name="name"/>, preferring the one with the fewest
    /// extra words: "Partner insurance" finds "Partner car insurance", "Partner phone" finds "Phone".
    /// </summary>
    private static Item? BestMatch(string name, IEnumerable<Item> candidates)
    {
        var words = Words(name);
        return candidates
            .Select(c => (Item: c, Words: Words(c.Name)))
            .Select(c => (c.Item, Shared: c.Words.Count(words.Contains), Extra: c.Words.Count(w => !words.Contains(w))))
            .Where(c => c.Shared > 0)
            .OrderByDescending(c => c.Shared * 10 - c.Extra)
            .Select(c => c.Item)
            .FirstOrDefault();
    }

    private static void ApplyHint(Item item, string hint, Dictionary<string, string> categories, List<string> warnings, int line)
    {
        foreach (var part in hint.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var colon = part.IndexOf(':', StringComparison.Ordinal);
            var key = (colon < 0 ? part : part[..colon]).Trim();
            var value = colon < 0 ? null : part[(colon + 1)..].Trim();
            if (key.Equals("match", StringComparison.OrdinalIgnoreCase)) item.Match = NullIfEmpty(value);
            else if (key.Equals("group", StringComparison.OrdinalIgnoreCase)) item.Group = NullIfEmpty(value);
            else if (categories.TryGetValue(key, out var category))
            {
                item.Category = category;
                if (value is { Length: > 0 }) item.Match = value;
            }
            else warnings.Add($"Line {line}: \"{key}\" isn't a category. Use one of your categories, \"match: text\" or \"group: name\".");
        }
    }

    private static HashSet<string> Words(string s) =>
        NonWord().Split(s.ToLowerInvariant()).Where(w => w.Length > 0).ToHashSet();

    private static bool Same(string a, string b) => Words(a).SetEquals(Words(b));

    private static string? NullIfEmpty(string? s) => string.IsNullOrWhiteSpace(s) ? null : s;

    private enum Section { Income, Expense, Due }

    private sealed class Item
    {
        public required string Name { get; init; }
        public BudgetKind Kind { get; init; }
        public decimal Amount { get; init; }
        public string? Group { get; set; }
        public string? Category { get; set; }
        public string? Match { get; set; }
        public BudgetDueRule DueRule { get; set; }
        public int? DueDay { get; set; }
        public string? Note { get; init; }
    }

    // "Rent = 1850", "WiFi $40", "Salary: $3,800", "Food = 0 (paid from savings)"
    [GeneratedRegex(@"^(?<name>.+?)\s*(?:=|:)?\s*\$?\s*(?<amount>\d[\d,]*(?:\.\d+)?)\s*(?:\((?<note>[^)]*)\))?$")]
    private static partial Regex ItemLine();

    [GeneratedRegex(@"\[(?<hint>[^\]]*)\]\s*$")]
    private static partial Regex HintPart();

    [GeneratedRegex(@"^(?<name>.+?)\s+(?:is\s+)?due\s+(?:on\s+)?(?<rule>.+)$", RegexOptions.IgnoreCase)]
    private static partial Regex DueLine();

    [GeneratedRegex(@"\d{1,2}")]
    private static partial Regex DayNumber();

    [GeneratedRegex(@"[^a-z0-9]+")]
    private static partial Regex NonWord();
}
