using System.Security.Cryptography;
using System.Text;
using FinanceTracker.Core.Domain;
using FinanceTracker.Infrastructure.Data;
using FinanceTracker.Infrastructure.Security;
using FinanceTracker.Infrastructure.Services;
using FinanceTracker.Tests;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Npgsql;

namespace FinanceTracker.Core.Tests;

public sealed class VaultTests : IDisposable
{
    private const string Password = "correct horse battery staple";
    private readonly TestDatabase _database = new();
    private readonly VaultKeyHolder _keys = new(TimeProvider.System);
    private readonly VaultService _vault;
    private readonly ContextFactory _contexts;

    public VaultTests()
    {
        _contexts = new ContextFactory(_database.ConnectionString);
        using (var db = _contexts.CreateDbContext())
        {
            db.Database.Migrate();
        }

        _vault = new VaultService(_keys, _contexts, TimeProvider.System, NullLogger<VaultService>.Instance);
    }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public void Secret_protector_round_trips_and_detects_tampering()
    {
        var key = RandomNumberGenerator.GetBytes(32);
        var blob = SecretProtector.Seal(key, "https://user:pass@bridge.example/simplefin", "SimpleFinAccessUrl");

        Assert.Equal("https://user:pass@bridge.example/simplefin", SecretProtector.Open(key, blob, "SimpleFinAccessUrl"));
        Assert.ThrowsAny<CryptographicException>(() => SecretProtector.Open(key, blob, "CoinbaseApiKey")); // wrong purpose
        blob[^1] ^= 0xFF;
        Assert.ThrowsAny<CryptographicException>(() => SecretProtector.Open(key, blob, "SimpleFinAccessUrl"));
    }

    [Fact]
    public async Task Secrets_and_the_password_never_reach_the_database_in_plaintext()
    {
        Assert.True((await _vault.SetupAsync(Password, Ct)).Success);
        const string secret = "https://SECRET-USER:SECRET-PASS@beta-bridge.simplefin.org/simplefin";
        await using (var db = _contexts.CreateDbContext())
        {
            await new CredentialStore(db, _keys).SaveAsync(CredentialKind.SimpleFinAccessUrl, secret, null, Ct);
        }

        _vault.Lock();
        await using (var db = _contexts.CreateDbContext())
        {
            var credential = await db.Credentials.SingleAsync(Ct);
            Assert.DoesNotContain("SECRET-PASS", Encoding.Latin1.GetString(credential.Ciphertext), StringComparison.Ordinal);
            var vault = await db.Vault.SingleAsync(Ct);
            Assert.DoesNotContain(Password, Encoding.Latin1.GetString(vault.Check), StringComparison.Ordinal);
            Assert.DoesNotContain(Password, vault.Salt, StringComparison.Ordinal);
        }
    }

    [Fact]
    public async Task Wrong_password_is_rejected_and_backs_off()
    {
        await _vault.SetupAsync(Password, Ct);
        _vault.Lock();

        for (var i = 0; i < 3; i++)
        {
            Assert.False((await _vault.UnlockAsync("wrong password!!", Ct)).Success);
        }

        var locked = await _vault.UnlockAsync(Password, Ct);
        Assert.False(locked.Success);
        Assert.NotNull(locked.RetryAfter);
        Assert.Equal(VaultState.Locked, await _vault.GetStateAsync(Ct));
    }

    [Fact]
    public async Task Someone_elses_wrong_guesses_do_not_lock_the_owner_out()
    {
        await _vault.SetupAsync(Password, Ct);
        _vault.Lock();

        for (var i = 0; i < 5; i++)
        {
            Assert.False((await _vault.UnlockAsync("wrong password!!", "203.0.113.9", Ct)).Success);
        }

        Assert.NotNull((await _vault.UnlockAsync(Password, "203.0.113.9", Ct)).RetryAfter);
        Assert.True((await _vault.UnlockAsync(Password, "198.51.100.4", Ct)).Success);
    }

    [Fact]
    public async Task Short_passwords_are_refused()
    {
        Assert.False((await _vault.SetupAsync("short", Ct)).Success);
        Assert.Equal(VaultState.NotInitialized, await _vault.GetStateAsync(Ct));
    }

    [Fact]
    public async Task Only_one_vault_can_be_created()
    {
        Assert.True((await _vault.SetupAsync(Password, Ct)).Success);
        var other = new VaultService(new VaultKeyHolder(TimeProvider.System), _contexts, TimeProvider.System, NullLogger<VaultService>.Instance);
        Assert.False((await other.SetupAsync("another long password", Ct)).Success);
    }

    [Fact]
    public async Task Change_password_reseals_credentials()
    {
        await _vault.SetupAsync(Password, Ct);
        await using (var db = _contexts.CreateDbContext())
        {
            await new CredentialStore(db, _keys).SaveAsync(CredentialKind.EtherscanApiKey, "etherscan-key-123", null, Ct);
        }

        Assert.True((await _vault.ChangePasswordAsync(Password, "a brand new long password", Ct)).Success);
        _vault.Lock();

        Assert.False((await _vault.UnlockAsync(Password, Ct)).Success);
        Assert.True((await _vault.UnlockAsync("a brand new long password", Ct)).Success);
        await using (var db = _contexts.CreateDbContext())
        {
            var stored = await new CredentialStore(db, _keys).GetAsync(CredentialKind.EtherscanApiKey, Ct);
            Assert.Equal("etherscan-key-123", stored?.Secret);
        }
    }

    [Fact]
    public async Task Locked_vault_cannot_seal_or_open_secrets()
    {
        await _vault.SetupAsync(Password, Ct);
        _vault.Lock();
        Assert.Throws<VaultLockedException>(() => _keys.SealSecret("x", "y"));
        Assert.Throws<VaultLockedException>(() => _keys.OpenSecret([1, 2, 3], "y"));
    }

    [Fact]
    public async Task Every_table_has_row_level_security()
    {
        // Neon can expose tables through its Data API; with RLS on and no policies, that exposes nothing.
        await using var connection = new NpgsqlConnection(_database.ConnectionString);
        await connection.OpenAsync(Ct);
        await using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT c.relname FROM pg_class c JOIN pg_namespace n ON n.oid = c.relnamespace
            WHERE n.nspname = 'public' AND c.relkind = 'r' AND NOT c.relrowsecurity AND c.relname <> '__EFMigrationsHistory'
            """;
        var missing = new List<string>();
        await using (var reader = await command.ExecuteReaderAsync(Ct))
        {
            while (await reader.ReadAsync(Ct))
            {
                missing.Add(reader.GetString(0));
            }
        }

        Assert.Empty(missing);
    }

    [Theory]
    [InlineData("postgresql://neondb_owner:p%40ss@ep-cool-1.us-east-1.aws.neon.tech/neondb?sslmode=require&channel_binding=require",
        "ep-cool-1.us-east-1.aws.neon.tech", "neondb", "neondb_owner", "p@ss", SslMode.VerifyFull)]
    [InlineData("postgres://postgres:postgres@localhost:54330/finance_dev", "localhost", "finance_dev", "postgres", "postgres", SslMode.Prefer)]
    public void Database_urls_become_connection_strings(string url, string host, string database, string user, string password, SslMode ssl)
    {
        var builder = new NpgsqlConnectionStringBuilder(DatabaseConfig.FromUrl(url));
        Assert.Equal(host, builder.Host);
        Assert.Equal(database, builder.Database);
        Assert.Equal(user, builder.Username);
        Assert.Equal(password, builder.Password);
        Assert.Equal(ssl, builder.SslMode);
    }

    public void Dispose()
    {
        _vault.Lock();
        _vault.Dispose();
        _database.Dispose();
    }

    private sealed class ContextFactory(string connectionString) : IDbContextFactory<FinanceDbContext>
    {
        public FinanceDbContext CreateDbContext() =>
            new(new DbContextOptionsBuilder<FinanceDbContext>().UseNpgsql(connectionString).Options);
    }
}
