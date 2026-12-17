using System.Security.Cryptography;

namespace FinanceTracker.Infrastructure.Security;

public sealed class VaultLockedException() : InvalidOperationException("The vault is locked.");

/// <summary>
/// Holds the unlocked key material and the session token in memory only, never in the database.
/// Everything is wiped on <see cref="Clear"/>.
/// </summary>
public sealed class VaultKeyHolder(TimeProvider time)
{
    private readonly Lock _gate = new();
    private byte[]? _masterKey;
    private byte[]? _secretsKey;
    private byte[]? _sessionHash;
    private long _lastActivityTicks;

    public bool IsUnlocked
    {
        get { lock (_gate) { return _masterKey is not null; } }
    }

    /// <summary>Minutes of inactivity before auto-lock (user-configurable, persisted in settings).</summary>
    public int IdleLockMinutes { get; set; } = 15;

    public DateTimeOffset LastActivity => new(Interlocked.Read(ref _lastActivityTicks), TimeSpan.Zero);

    /// <summary>HKDF purpose for the key that seals API credentials and the vault check value.</summary>
    public const string SecretsPurpose = "FinanceTracker/credentials/v1";

    public void Set(byte[] masterKey)
    {
        lock (_gate)
        {
            ClearUnsafe();
            _masterKey = masterKey;
            _secretsKey = KeyDerivation.DeriveSubkey(masterKey, SecretsPurpose);
            Touch();
        }
    }

    public bool MatchesMasterKey(ReadOnlySpan<byte> candidate)
    {
        lock (_gate)
        {
            return _masterKey is not null && CryptographicOperations.FixedTimeEquals(_masterKey, candidate);
        }
    }

    public byte[] SealSecret(string plaintext, string purpose)
    {
        lock (_gate)
        {
            return SecretProtector.Seal(_secretsKey ?? throw new VaultLockedException(), plaintext, purpose);
        }
    }

    public string OpenSecret(byte[] sealedBlob, string purpose)
    {
        lock (_gate)
        {
            return SecretProtector.Open(_secretsKey ?? throw new VaultLockedException(), sealedBlob, purpose);
        }
    }

    /// <summary>Creates a fresh random session token; only its hash is kept.</summary>
    public string CreateSession()
    {
        var token = RandomNumberGenerator.GetBytes(32);
        lock (_gate)
        {
            _sessionHash = SHA256.HashData(token);
        }

        return Convert.ToBase64String(token).TrimEnd('=').Replace('+', '-').Replace('/', '_');
    }

    public bool ValidateSession(string? token)
    {
        if (string.IsNullOrEmpty(token) || token.Length > 128)
        {
            return false;
        }

        var hash = SHA256.HashData(DecodeToken(token));
        lock (_gate)
        {
            return _sessionHash is not null && _masterKey is not null && CryptographicOperations.FixedTimeEquals(_sessionHash, hash);
        }
    }

    private static byte[] DecodeToken(string token)
    {
        try
        {
            var b64 = token.Replace('-', '+').Replace('_', '/');
            b64 += new string('=', (4 - b64.Length % 4) % 4);
            return Convert.FromBase64String(b64);
        }
        catch (FormatException)
        {
            return [];
        }
    }

    public void Touch() => Interlocked.Exchange(ref _lastActivityTicks, time.GetUtcNow().UtcTicks);

    public void Clear()
    {
        lock (_gate)
        {
            ClearUnsafe();
        }
    }

    private void ClearUnsafe()
    {
        if (_masterKey is not null) CryptographicOperations.ZeroMemory(_masterKey);
        if (_secretsKey is not null) CryptographicOperations.ZeroMemory(_secretsKey);
        if (_sessionHash is not null) CryptographicOperations.ZeroMemory(_sessionHash);
        _masterKey = null;
        _secretsKey = null;
        _sessionHash = null;
    }
}
