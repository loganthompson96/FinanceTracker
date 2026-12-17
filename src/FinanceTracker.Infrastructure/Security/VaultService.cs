using System.Security.Cryptography;
using FinanceTracker.Infrastructure.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace FinanceTracker.Infrastructure.Security;

public enum VaultState
{
    NotInitialized,
    Locked,
    Unlocked,
}

public sealed record VaultResult(bool Success, string? Error = null, TimeSpan? RetryAfter = null)
{
    public static readonly VaultResult Ok = new(true);
}

/// <summary>
/// Owns the master password: creating the vault, unlocking, locking and changing the password. The password is
/// never stored. Its Argon2id key seals the API credentials and a check value; opening the check proves the password.
/// </summary>
public sealed class VaultService(VaultKeyHolder keys, IDbContextFactory<FinanceDbContext> dbs, TimeProvider time, ILogger<VaultService> logger) : IDisposable
{
    public const int MinPasswordLength = 10;
    internal const string CheckPurpose = "FinanceTracker/vault-check/v1";
    internal const string CheckPlaintext = "FinanceTracker vault check";

    /// <summary>Clients tracked for backoff before old entries are pruned, so the table can't grow without bound.</summary>
    private const int MaxTrackedClients = 10_000;

    private readonly SemaphoreSlim _gate = new(1, 1);

    // Wrong-password backoff per client address, so someone guessing from elsewhere can't lock the owner out.
    private readonly Dictionary<string, (int Failures, DateTimeOffset LockedOutUntil)> _failures = new(StringComparer.Ordinal);
    private bool _initialized;

    public async Task<VaultState> GetStateAsync(CancellationToken ct)
    {
        if (keys.IsUnlocked)
        {
            return VaultState.Unlocked;
        }

        return await IsInitializedAsync(ct) ? VaultState.Locked : VaultState.NotInitialized;
    }

    public static string? ValidateNewPassword(string? password)
    {
        if (string.IsNullOrEmpty(password) || password.Length < MinPasswordLength)
        {
            return $"Password must be at least {MinPasswordLength} characters.";
        }

        return password.Length > 1024 ? "Password is too long." : null;
    }

    public async Task<VaultResult> SetupAsync(string password, CancellationToken ct)
    {
        if (ValidateNewPassword(password) is { } error)
        {
            return new VaultResult(false, error);
        }

        await _gate.WaitAsync(ct);
        try
        {
            if (await IsInitializedAsync(ct))
            {
                return new VaultResult(false, "A vault already exists.");
            }

            var parameters = VaultFile.CreateNew();
            var key = await KeyDerivation.DeriveMasterKeyAsync(password, parameters);
            var record = new VaultRecord { Salt = parameters.Salt, Check = SealCheck(key) };
            record.SetParameters(parameters);

            await using var db = await dbs.CreateDbContextAsync(ct);
            db.Vault.Add(record);
            try
            {
                await db.SaveChangesAsync(ct);
            }
            catch (DbUpdateException)
            {
                // Lost a race with another setup request: the primary key allows only one vault.
                CryptographicOperations.ZeroMemory(key);
                return new VaultResult(false, "A vault already exists.");
            }

            _initialized = true;
            keys.Set(key);
            logger.LogInformation("Vault created");
            return VaultResult.Ok;
        }
        finally
        {
            _gate.Release();
        }
    }

    public Task<VaultResult> UnlockAsync(string password, CancellationToken ct) => UnlockAsync(password, "local", ct);

    /// <param name="client">Who is asking (their IP address); wrong attempts back off per client.</param>
    public async Task<VaultResult> UnlockAsync(string password, string client, CancellationToken ct)
    {
        await _gate.WaitAsync(ct);
        try
        {
            var now = time.GetUtcNow();
            _failures.TryGetValue(client, out var failure);
            if (now < failure.LockedOutUntil)
            {
                return new VaultResult(false, "Too many attempts. Try again later.", failure.LockedOutUntil - now);
            }

            await using var db = await dbs.CreateDbContextAsync(ct);
            if (await db.Vault.AsNoTracking().SingleOrDefaultAsync(ct) is not { } record)
            {
                return new VaultResult(false, "No vault exists yet.");
            }

            var key = await KeyDerivation.DeriveMasterKeyAsync(password ?? string.Empty, record.Parameters);
            if (!OpensCheck(key, record.Check))
            {
                CryptographicOperations.ZeroMemory(key);
                var failures = failure.Failures + 1;
                // Exponential backoff after 3 failures: 2s, 4s, 8s ... capped at 5 minutes.
                var lockedOutUntil = failures >= 3 ? now + TimeSpan.FromSeconds(Math.Min(300, Math.Pow(2, failures - 2))) : DateTimeOffset.MinValue;
                RecordFailure(client, failures, lockedOutUntil, now);
                logger.LogWarning("Failed unlock attempt ({Count} from this client)", failures);
                return new VaultResult(false, "Incorrect password.");
            }

            _failures.Remove(client);
            keys.Set(key);
            return VaultResult.Ok;
        }
        finally
        {
            _gate.Release();
        }
    }

    private void RecordFailure(string client, int failures, DateTimeOffset lockedOutUntil, DateTimeOffset now)
    {
        if (_failures.Count >= MaxTrackedClients && !_failures.ContainsKey(client))
        {
            // Forget clients whose backoff has run out; if that isn't enough, start over.
            foreach (var stale in _failures.Where(f => f.Value.LockedOutUntil < now).Select(f => f.Key).ToList())
            {
                _failures.Remove(stale);
            }

            if (_failures.Count >= MaxTrackedClients)
            {
                _failures.Clear();
            }
        }

        _failures[client] = (failures, lockedOutUntil);
    }

    public void Lock()
    {
        keys.Clear();
        logger.LogInformation("Vault locked");
    }

    public async Task<VaultResult> ChangePasswordAsync(string currentPassword, string newPassword, CancellationToken ct)
    {
        if (ValidateNewPassword(newPassword) is { } error)
        {
            return new VaultResult(false, error);
        }

        await _gate.WaitAsync(ct);
        try
        {
            await using var db = await dbs.CreateDbContextAsync(ct);
            if (!keys.IsUnlocked || await db.Vault.SingleOrDefaultAsync(ct) is not { } record)
            {
                return new VaultResult(false, "Vault is locked.");
            }

            var current = await KeyDerivation.DeriveMasterKeyAsync(currentPassword, record.Parameters);
            var matches = keys.MatchesMasterKey(current);
            CryptographicOperations.ZeroMemory(current);
            if (!matches)
            {
                return new VaultResult(false, "Current password is incorrect.");
            }

            var parameters = VaultFile.CreateNew();
            var newKey = await KeyDerivation.DeriveMasterKeyAsync(newPassword, parameters);
            var newSecretsKey = KeyDerivation.DeriveSubkey(newKey, VaultKeyHolder.SecretsPurpose);
            try
            {
                // One transaction: the credentials and the vault row switch to the new key together, or not at all.
                await using var tx = await db.Database.BeginTransactionAsync(ct);
                foreach (var credential in await db.Credentials.ToListAsync(ct))
                {
                    var purpose = credential.Kind.ToString();
                    credential.Ciphertext = SecretProtector.Seal(newSecretsKey, keys.OpenSecret(credential.Ciphertext, purpose), purpose);
                }

                record.SetParameters(parameters);
                record.Check = SecretProtector.Seal(newSecretsKey, CheckPlaintext, CheckPurpose);
                await db.SaveChangesAsync(ct);
                await tx.CommitAsync(ct);
            }
            finally
            {
                CryptographicOperations.ZeroMemory(newSecretsKey);
            }

            keys.Set(newKey);
            logger.LogInformation("Vault password changed");
            return VaultResult.Ok;
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>Seals the check value with the secrets key derived from <paramref name="masterKey"/>.</summary>
    internal static byte[] SealCheck(ReadOnlySpan<byte> masterKey)
    {
        var secretsKey = KeyDerivation.DeriveSubkey(masterKey, VaultKeyHolder.SecretsPurpose);
        try
        {
            return SecretProtector.Seal(secretsKey, CheckPlaintext, CheckPurpose);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(secretsKey);
        }
    }

    private static bool OpensCheck(ReadOnlySpan<byte> masterKey, byte[] check)
    {
        var secretsKey = KeyDerivation.DeriveSubkey(masterKey, VaultKeyHolder.SecretsPurpose);
        try
        {
            return SecretProtector.Open(secretsKey, check, CheckPurpose) == CheckPlaintext;
        }
        catch (CryptographicException)
        {
            return false;
        }
        finally
        {
            CryptographicOperations.ZeroMemory(secretsKey);
        }
    }

    private async Task<bool> IsInitializedAsync(CancellationToken ct)
    {
        if (!_initialized)
        {
            await using var db = await dbs.CreateDbContextAsync(ct);
            _initialized = await db.Vault.AnyAsync(ct);
        }

        return _initialized;
    }

    public void Dispose() => _gate.Dispose();
}
