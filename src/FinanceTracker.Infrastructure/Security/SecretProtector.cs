using System.Security.Cryptography;
using System.Text;

namespace FinanceTracker.Infrastructure.Security;

/// <summary>
/// AES-256-GCM envelope for API secrets. Layout: [version:1][nonce:12][tag:16][ciphertext].
/// The associated data binds each blob to its purpose so blobs cannot be swapped between credentials.
/// </summary>
public static class SecretProtector
{
    private const byte FormatVersion = 1;
    private const int NonceSize = 12;
    private const int TagSize = 16;

    public static byte[] Seal(ReadOnlySpan<byte> key, string plaintext, string associatedData)
    {
        var plainBytes = Encoding.UTF8.GetBytes(plaintext);
        try
        {
            var output = new byte[1 + NonceSize + TagSize + plainBytes.Length];
            output[0] = FormatVersion;
            var nonce = output.AsSpan(1, NonceSize);
            RandomNumberGenerator.Fill(nonce);
            using var aes = new AesGcm(key, TagSize);
            aes.Encrypt(nonce, plainBytes, output.AsSpan(1 + NonceSize + TagSize), output.AsSpan(1 + NonceSize, TagSize),
                Encoding.UTF8.GetBytes(associatedData));
            return output;
        }
        finally
        {
            CryptographicOperations.ZeroMemory(plainBytes);
        }
    }

    public static string Open(ReadOnlySpan<byte> key, ReadOnlySpan<byte> sealedBlob, string associatedData)
    {
        if (sealedBlob.Length < 1 + NonceSize + TagSize || sealedBlob[0] != FormatVersion)
        {
            throw new CryptographicException("Unsupported secret format.");
        }

        var cipher = sealedBlob[(1 + NonceSize + TagSize)..];
        var plain = new byte[cipher.Length];
        try
        {
            using var aes = new AesGcm(key, TagSize);
            aes.Decrypt(sealedBlob.Slice(1, NonceSize), cipher, sealedBlob.Slice(1 + NonceSize, TagSize), plain,
                Encoding.UTF8.GetBytes(associatedData));
            return Encoding.UTF8.GetString(plain);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(plain);
        }
    }
}
