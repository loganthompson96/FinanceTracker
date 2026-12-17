namespace FinanceTracker.Infrastructure.Security;

/// <summary>
/// The vault's one row: the Argon2id parameters for the master password and a check value sealed with the key
/// derived from it. Opening the check proves the password; the password itself is never stored.
/// </summary>
public sealed class VaultRecord
{
    public const int SingletonId = 1;

    public int Id { get; set; } = SingletonId;
    public int Version { get; set; }
    public required string Salt { get; set; }
    public int MemoryKiB { get; set; }
    public int Iterations { get; set; }
    public int Parallelism { get; set; }
    public required byte[] Check { get; set; }
    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;

    public VaultFile Parameters => new(Version, Salt, MemoryKiB, Iterations, Parallelism);

    public void SetParameters(VaultFile parameters)
    {
        Version = parameters.Version;
        Salt = parameters.Salt;
        MemoryKiB = parameters.MemoryKiB;
        Iterations = parameters.Iterations;
        Parallelism = parameters.Parallelism;
    }
}
