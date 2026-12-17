using System.Security.Cryptography;
using System.Text;
using Konscious.Security.Cryptography;

namespace FinanceTracker.Infrastructure.Security;

/// <summary>Non-secret parameters persisted in vault.json.</summary>
public sealed record VaultFile(int Version, string Salt, int MemoryKiB, int Iterations, int Parallelism)
{
    public static VaultFile CreateNew() => new(
        Version: 1,
        Salt: Convert.ToBase64String(RandomNumberGenerator.GetBytes(16)),
        MemoryKiB: 64 * 1024,
        Iterations: 3,
        Parallelism: 4);
}

public static class KeyDerivation
{
    public const int KeyLength = 32;

    /// <summary>Derives the 256-bit master key from the password with Argon2id.</summary>
    public static async Task<byte[]> DeriveMasterKeyAsync(string password, VaultFile vault)
    {
        var passwordBytes = Encoding.UTF8.GetBytes(password);
        try
        {
            using var argon = new Argon2id(passwordBytes)
            {
                Salt = Convert.FromBase64String(vault.Salt),
                MemorySize = vault.MemoryKiB,
                Iterations = vault.Iterations,
                DegreeOfParallelism = vault.Parallelism,
            };
            var derived = await argon.GetBytesAsync(KeyLength);
            var pinned = GC.AllocateArray<byte>(KeyLength, pinned: true);
            derived.CopyTo(pinned, 0);
            CryptographicOperations.ZeroMemory(derived);
            return pinned;
        }
        finally
        {
            CryptographicOperations.ZeroMemory(passwordBytes);
        }
    }

    /// <summary>Derives an independent purpose-specific subkey from the master key (HKDF-SHA256).</summary>
    public static byte[] DeriveSubkey(ReadOnlySpan<byte> masterKey, string purpose)
    {
        var key = GC.AllocateArray<byte>(KeyLength, pinned: true);
        HKDF.DeriveKey(HashAlgorithmName.SHA256, masterKey, key, salt: [], info: Encoding.UTF8.GetBytes(purpose));
        return key;
    }
}
