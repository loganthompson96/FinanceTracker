using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using FinanceTracker.Core.Providers;

namespace FinanceTracker.Infrastructure.Import;

public sealed record CsvMapping(
    int DateColumn,
    int DescriptionColumn,
    int? AmountColumn,
    int? DebitColumn,
    int? CreditColumn,
    bool HasHeader,
    bool InvertAmounts,
    string? DateFormat);

/// <summary>Parses bank CSV and OFX/QFX statement exports for accounts SimpleFIN can't reach.</summary>
public static partial class StatementImporter
{
    public const int MaxBytes = 5 * 1024 * 1024;

    public static IReadOnlyList<string[]> ReadCsv(string text)
    {
        var rows = new List<string[]>();
        var row = new List<string>();
        var field = new StringBuilder();
        var inQuotes = false;
        for (var i = 0; i < text.Length; i++)
        {
            var c = text[i];
            if (inQuotes)
            {
                if (c == '"' && i + 1 < text.Length && text[i + 1] == '"') { field.Append('"'); i++; }
                else if (c == '"') { inQuotes = false; }
                else { field.Append(c); }
                continue;
            }

            switch (c)
            {
                case '"': inQuotes = true; break;
                case ',': row.Add(field.ToString()); field.Clear(); break;
                case '\r': break;
                case '\n':
                    row.Add(field.ToString()); field.Clear();
                    if (row.Exists(f => f.Length > 0)) rows.Add([.. row]);
                    row.Clear();
                    break;
                default: field.Append(c); break;
            }
        }

        row.Add(field.ToString());
        if (row.Exists(f => f.Length > 0)) rows.Add([.. row]);
        return rows;
    }

    public static IReadOnlyList<ProviderTransaction> ParseCsv(string text, CsvMapping map)
    {
        var rows = ReadCsv(text).Skip(map.HasHeader ? 1 : 0);
        var result = new List<ProviderTransaction>();
        var seen = new Dictionary<string, int>();
        var line = map.HasHeader ? 1 : 0;
        foreach (var r in rows)
        {
            line++;
            string Cell(int index) => index < r.Length ? r[index].Trim() : string.Empty;
            if (!TryParseDate(Cell(map.DateColumn), map.DateFormat, out var date))
            {
                throw new FormatException($"Row {line}: can't read date '{Cell(map.DateColumn)}'.");
            }

            decimal amount;
            if (map.AmountColumn is { } ac)
            {
                amount = ParseMoney(Cell(ac)) ?? throw new FormatException($"Row {line}: can't read amount '{Cell(ac)}'.");
            }
            else
            {
                var debit = map.DebitColumn is { } dc ? ParseMoney(Cell(dc)) ?? 0m : 0m;
                var credit = map.CreditColumn is { } cc ? ParseMoney(Cell(cc)) ?? 0m : 0m;
                amount = credit - Math.Abs(debit);
            }

            if (map.InvertAmounts)
            {
                amount = -amount;
            }

            var description = Cell(map.DescriptionColumn);
            result.Add(new ProviderTransaction(StableId(date, amount, description, seen), date, amount, "USD",
                description.Length == 0 ? "(no description)" : description, null, false));
        }

        return result;
    }

    public static IReadOnlyList<ProviderTransaction> ParseOfx(string text)
    {
        var result = new List<ProviderTransaction>();
        var seen = new Dictionary<string, int>();
        foreach (Match block in OfxTransactionRegex().Matches(text))
        {
            var body = block.Groups[1].Value;
            string? Tag(string name)
            {
                var m = Regex.Match(body, $@"<{name}>([^<\r\n]*)", RegexOptions.IgnoreCase, TimeSpan.FromSeconds(1));
                return m.Success ? m.Groups[1].Value.Trim() : null;
            }

            var posted = Tag("DTPOSTED");
            if (posted is null || posted.Length < 8
                || !DateOnly.TryParseExact(posted[..8], "yyyyMMdd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var date)
                || ParseMoney(Tag("TRNAMT")) is not { } amount)
            {
                continue;
            }

            var name = Tag("NAME") ?? Tag("PAYEE") ?? string.Empty;
            var memo = Tag("MEMO");
            var description = string.IsNullOrEmpty(memo) || memo == name ? name : $"{name} {memo}".Trim();
            var id = Tag("FITID") is { Length: > 0 } fitId ? "ofx:" + fitId : StableId(date, amount, description, seen);
            result.Add(new ProviderTransaction(id, date, amount, "USD", description.Length == 0 ? "(no description)" : description, name, false));
        }

        return result;
    }

    private static bool TryParseDate(string text, string? format, out DateOnly date)
    {
        if (!string.IsNullOrWhiteSpace(format))
        {
            return DateOnly.TryParseExact(text, format, CultureInfo.InvariantCulture, DateTimeStyles.None, out date);
        }

        string[] formats = ["MM/dd/yyyy", "M/d/yyyy", "yyyy-MM-dd", "MM/dd/yy", "M/d/yy", "MM-dd-yyyy", "yyyyMMdd"];
        return DateOnly.TryParseExact(text, formats, CultureInfo.InvariantCulture, DateTimeStyles.None, out date)
               || DateOnly.TryParse(text, CultureInfo.GetCultureInfo("en-US"), out date);
    }

    private static decimal? ParseMoney(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return null;
        }

        var t = text.Trim().Replace("$", "", StringComparison.Ordinal).Replace(",", "", StringComparison.Ordinal);
        var negative = t.StartsWith('(') && t.EndsWith(')');
        t = t.Trim('(', ')');
        return decimal.TryParse(t, NumberStyles.Number, CultureInfo.InvariantCulture, out var d) ? (negative ? -d : d) : null;
    }

    /// <summary>Deterministic id so re-importing the same file never duplicates rows (identical rows get an ordinal).</summary>
    private static string StableId(DateOnly date, decimal amount, string description, Dictionary<string, int> seen)
    {
        var key = $"{date:yyyy-MM-dd}|{amount.ToString(CultureInfo.InvariantCulture)}|{description}";
        seen[key] = seen.TryGetValue(key, out var n) ? n + 1 : 1;
        return "imp:" + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes($"{key}|{seen[key]}")))[..32];
    }

    [GeneratedRegex(@"<STMTTRN>(.*?)(?:</STMTTRN>|(?=<STMTTRN>)|(?=</BANKTRANLIST>))", RegexOptions.Singleline | RegexOptions.IgnoreCase, 2000)]
    private static partial Regex OfxTransactionRegex();
}
