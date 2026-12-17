using System.Security.Cryptography;
using System.Text.Json;
using FinanceTracker.Infrastructure.Security;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;

namespace FinanceTracker.Infrastructure.Data;

/// <summary>
/// Copies the old encrypted SQLite vault (finance.db + vault.json) into an empty Postgres database.
/// The vault keeps its Argon2id salt and parameters, so the same master password unlocks it and the sealed
/// credentials copy over as they are: they are never decrypted here.
/// </summary>
public static class LegacyImport
{
    public static async Task<int> RunAsync(string targetConnectionString, string dataDirectory, Func<string> readPassword, TextWriter output, CancellationToken ct)
    {
        var vaultPath = Path.Combine(dataDirectory, "vault.json");
        var databasePath = Path.Combine(dataDirectory, "finance.db");
        if (!File.Exists(vaultPath) || !File.Exists(databasePath))
        {
            await output.WriteLineAsync($"No local vault found in {dataDirectory}.");
            return 1;
        }

        var parameters = JsonSerializer.Deserialize<VaultFile>(await File.ReadAllTextAsync(vaultPath, ct))
            ?? throw new InvalidDataException("vault.json is empty.");
        var key = await KeyDerivation.DeriveMasterKeyAsync(readPassword(), parameters);
        try
        {
            SQLitePCL.Batteries_V2.Init();
            var sourceOptions = new DbContextOptionsBuilder<FinanceDbContext>().UseSqlite(SqliteConnectionString(databasePath, key)).Options;
            await using var source = new LegacySqliteContext(sourceOptions);
            try
            {
                await source.Accounts.CountAsync(ct);
            }
            catch (SqliteException)
            {
                await output.WriteLineAsync("Incorrect password.");
                return 1;
            }

            var targetOptions = new DbContextOptionsBuilder<FinanceDbContext>().UseNpgsql(targetConnectionString).Options;
            await using var target = new FinanceDbContext(targetOptions);
            await output.WriteLineAsync("Applying migrations to the target database…");
            await target.Database.MigrateAsync(ct);
            if (await target.Vault.AnyAsync(ct) || await target.Accounts.AnyAsync(ct))
            {
                await output.WriteLineAsync("The target database already has a vault or data. Import only into an empty database.");
                return 1;
            }

            await using var tx = await target.Database.BeginTransactionAsync(ct);
            // Parents before children, so foreign keys are satisfied as each table goes in.
            await CopyAsync(source.Accounts, target, output, ct);
            await CopyAsync(source.Transactions, target, output, ct);
            await CopyAsync(source.Holdings, target, output, ct);
            await CopyAsync(source.BalanceSnapshots, target, output, ct);
            await CopyAsync(source.NetWorthSnapshots, target, output, ct);
            await CopyAsync(source.Loans, target, output, ct);
            await CopyAsync(source.ManualAssets, target, output, ct);
            await CopyAsync(source.ManualAssetValues, target, output, ct);
            await CopyAsync(source.Credentials, target, output, ct);
            await CopyAsync(source.WalletAddresses, target, output, ct);
            await CopyAsync(source.CategoryRules, target, output, ct);
            await CopyAsync(source.Settings, target, output, ct);
            await CopyAsync(source.TransferReviews, target, output, ct);
            await CopyAsync(source.BudgetItems, target, output, ct);

            var record = new VaultRecord { Salt = parameters.Salt, Check = VaultService.SealCheck(key) };
            record.SetParameters(parameters);
            target.Vault.Add(record);
            await target.SaveChangesAsync(ct);
            await tx.CommitAsync(ct);
            await output.WriteLineAsync("Done. Unlock the app with your existing master password.");
            return 0;
        }
        finally
        {
            CryptographicOperations.ZeroMemory(key);
        }
    }

    private static async Task CopyAsync<T>(DbSet<T> rows, FinanceDbContext target, TextWriter output, CancellationToken ct)
        where T : class
    {
        var items = await rows.AsNoTracking().ToListAsync(ct);
        target.Set<T>().AddRange(items);
        await target.SaveChangesAsync(ct);
        target.ChangeTracker.Clear();
        await output.WriteLineAsync($"  {typeof(T).Name}: {items.Count}");
    }

    /// <summary>The old vault's SQLite3 Multiple Ciphers key: an HKDF subkey of the master key.</summary>
    private static string SqliteConnectionString(string databasePath, ReadOnlySpan<byte> masterKey)
    {
        var dbKey = KeyDerivation.DeriveSubkey(masterKey, "FinanceTracker/database/v1");
        try
        {
            return new SqliteConnectionStringBuilder
            {
                DataSource = databasePath,
                Mode = SqliteOpenMode.ReadWrite,
                Password = Convert.ToHexString(dbKey),
                Pooling = false,
            }.ToString();
        }
        finally
        {
            CryptographicOperations.ZeroMemory(dbKey);
        }
    }
}
