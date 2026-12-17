using System.Text;
using System.Text.Json;
using FinanceTracker.Core.Domain;
using FinanceTracker.Core.Providers;
using FinanceTracker.Infrastructure.Data;
using FinanceTracker.Infrastructure.Import;
using FinanceTracker.Infrastructure.Services;
using FinanceTracker.Infrastructure.Sync;
using Microsoft.EntityFrameworkCore;

namespace FinanceTracker.Api.Endpoints;

/// <summary>
/// CSV / OFX / QFX statement import. These endpoints read multipart forms, so ASP.NET's antiforgery
/// metadata is disabled; CSRF is enforced instead by ApiGuardMiddleware's required custom header,
/// SameSite=Strict session cookie and Origin check.
/// </summary>
public static class ImportEndpoints
{
    public static void MapImportEndpoints(this RouteGroupBuilder api)
    {
        var group = api.MapGroup("/import");

        group.MapPost("/preview", async (IFormFile file, CancellationToken ct) =>
        {
            if (await ReadAsync(file, ct) is not { } text)
            {
                return Results.Problem("File must be a CSV, OFX or QFX under 5 MB.", statusCode: 400);
            }

            if (IsOfx(file.FileName, text))
            {
                var parsed = StatementImporter.ParseOfx(text);
                return Results.Ok(new { Format = "ofx", Count = parsed.Count, Sample = parsed.Take(10) });
            }

            var rows = StatementImporter.ReadCsv(text);
            return Results.Ok(new { Format = "csv", Count = rows.Count, Rows = rows.Take(8) });
        }).DisableAntiforgery();

        group.MapPost("/", async (
            IFormFile file,
            [Microsoft.AspNetCore.Mvc.FromForm] Guid accountId,
            [Microsoft.AspNetCore.Mvc.FromForm] string? mapping,
            FinanceDbContext db,
            SyncService sync,
            SummaryService summary,
            CancellationToken ct) =>
        {
            var account = await db.Accounts.AsNoTracking().SingleOrDefaultAsync(a => a.Id == accountId, ct);
            if (account is null)
            {
                return Results.Problem("Pick an account to import into.", statusCode: 400);
            }

            if (await ReadAsync(file, ct) is not { } text)
            {
                return Results.Problem("File must be a CSV, OFX or QFX under 5 MB.", statusCode: 400);
            }

            IReadOnlyList<ProviderTransaction> transactions;
            try
            {
                if (IsOfx(file.FileName, text))
                {
                    transactions = StatementImporter.ParseOfx(text);
                }
                else
                {
                    var map = string.IsNullOrWhiteSpace(mapping)
                        ? null
                        : JsonSerializer.Deserialize<CsvMapping>(mapping, JsonSerializerOptions.Web);
                    if (map is null)
                    {
                        return Results.Problem("Choose which CSV columns hold the date, description and amount.", statusCode: 400);
                    }

                    transactions = StatementImporter.ParseCsv(text, map);
                }
            }
            catch (Exception ex) when (ex is FormatException or JsonException)
            {
                return Results.Problem(ex.Message, statusCode: 400);
            }

            // Re-use the sync upsert so imports dedupe and auto-categorize exactly like synced data.
            var source = account.Source;
            var providerAccount = new ProviderAccount(account.ExternalId ?? account.Id.ToString("N"), account.Name, account.Institution,
                account.Type, account.Currency, account.PostedBalance, account.AvailableBalance, account.BalanceAsOf ?? DateTimeOffset.UtcNow,
                account.Mask, transactions, []);
            if (source is not (AccountSource.Manual or AccountSource.Import))
            {
                // Synced accounts: insert transactions only, never touch the provider-owned balance/holdings.
                var added = await InsertOnlyAsync(db, account.Id, transactions, ct);
                return Results.Ok(new { Imported = added, Total = transactions.Count });
            }

            var count = await sync.ApplyAsync(new ProviderResult(source, [providerAccount], []), ct);
            await summary.RecordSnapshotAsync(ct);
            return Results.Ok(new { Imported = count, Total = transactions.Count });
        }).DisableAntiforgery();
    }

    private static async Task<int> InsertOnlyAsync(FinanceDbContext db, Guid accountId, IReadOnlyList<ProviderTransaction> transactions, CancellationToken ct)
    {
        var ids = transactions.Select(t => t.ExternalId).ToList();
        var existing = (await db.Transactions.Where(t => t.AccountId == accountId && ids.Contains(t.ExternalId))
            .Select(t => t.ExternalId).ToListAsync(ct)).ToHashSet();
        var rules = await db.CategoryRules.AsNoTracking().ToListAsync(ct);
        var added = 0;
        foreach (var t in transactions.DistinctBy(t => t.ExternalId).Where(t => !existing.Contains(t.ExternalId)))
        {
            db.Transactions.Add(new Transaction
            {
                AccountId = accountId, ExternalId = t.ExternalId, Date = t.Date, Amount = t.Amount, Currency = t.Currency,
                Description = t.Description, Payee = t.Payee, Pending = t.Pending,
                Category = Core.Categorizer.Categorize(t.Description, t.Payee, rules),
            });
            added++;
        }

        await db.SaveChangesAsync(ct);
        return added;
    }

    private static bool IsOfx(string fileName, string text) =>
        fileName.EndsWith(".ofx", StringComparison.OrdinalIgnoreCase) || fileName.EndsWith(".qfx", StringComparison.OrdinalIgnoreCase)
        || text.Contains("<OFX>", StringComparison.OrdinalIgnoreCase);

    private static async Task<string?> ReadAsync(IFormFile file, CancellationToken ct)
    {
        if (file.Length is 0 or > StatementImporter.MaxBytes)
        {
            return null;
        }

        var ext = Path.GetExtension(file.FileName).ToLowerInvariant();
        if (ext is not (".csv" or ".ofx" or ".qfx" or ".txt"))
        {
            return null;
        }

        using var reader = new StreamReader(file.OpenReadStream(), Encoding.UTF8, detectEncodingFromByteOrderMarks: true);
        return await reader.ReadToEndAsync(ct);
    }
}
