using FinanceTracker.Core.Domain;
using FinanceTracker.Infrastructure.Data;
using FinanceTracker.Infrastructure.Security;
using Microsoft.EntityFrameworkCore;

namespace FinanceTracker.Infrastructure.Services;

/// <summary>Stores API secrets sealed with AES-256-GCM. Plaintext only ever exists transiently in memory.</summary>
public sealed class CredentialStore(FinanceDbContext db, VaultKeyHolder keys)
{
    public async Task SaveAsync(CredentialKind kind, string secret, string? label, CancellationToken ct)
    {
        var sealedBlob = keys.SealSecret(secret, kind.ToString());
        var existing = await db.Credentials.SingleOrDefaultAsync(c => c.Kind == kind, ct);
        if (existing is null)
        {
            db.Credentials.Add(new Credential { Kind = kind, Label = label, Ciphertext = sealedBlob });
        }
        else
        {
            existing.Ciphertext = sealedBlob;
            existing.Label = label;
            existing.CreatedAt = DateTimeOffset.UtcNow;
            existing.LastSyncError = null;
        }

        await db.SaveChangesAsync(ct);
    }

    public async Task<(Credential Credential, string Secret)?> GetAsync(CredentialKind kind, CancellationToken ct)
    {
        var credential = await db.Credentials.SingleOrDefaultAsync(c => c.Kind == kind, ct);
        return credential is null ? null : (credential, keys.OpenSecret(credential.Ciphertext, kind.ToString()));
    }

    public async Task<bool> DeleteAsync(CredentialKind kind, CancellationToken ct) =>
        await db.Credentials.Where(c => c.Kind == kind).ExecuteDeleteAsync(ct) > 0;
}
