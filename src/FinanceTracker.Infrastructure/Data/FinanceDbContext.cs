using FinanceTracker.Core.Domain;
using FinanceTracker.Infrastructure.Security;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage.ValueConversion;

namespace FinanceTracker.Infrastructure.Data;

public class FinanceDbContext(DbContextOptions<FinanceDbContext> options) : DbContext(options)
{
    /// <summary>The old encrypted SQLite vault stored DateTimeOffset as binary ticks; only the importer reads it.</summary>
    protected virtual bool LegacySqlite => false;

    public DbSet<VaultRecord> Vault => Set<VaultRecord>();
    public DbSet<Account> Accounts => Set<Account>();
    public DbSet<Transaction> Transactions => Set<Transaction>();
    public DbSet<Holding> Holdings => Set<Holding>();
    public DbSet<BalanceSnapshot> BalanceSnapshots => Set<BalanceSnapshot>();
    public DbSet<NetWorthSnapshot> NetWorthSnapshots => Set<NetWorthSnapshot>();
    public DbSet<Loan> Loans => Set<Loan>();
    public DbSet<ManualAsset> ManualAssets => Set<ManualAsset>();
    public DbSet<ManualAssetValue> ManualAssetValues => Set<ManualAssetValue>();
    public DbSet<Credential> Credentials => Set<Credential>();
    public DbSet<WalletAddress> WalletAddresses => Set<WalletAddress>();
    public DbSet<CategoryRule> CategoryRules => Set<CategoryRule>();
    public DbSet<AppSetting> Settings => Set<AppSetting>();
    public DbSet<TransferReview> TransferReviews => Set<TransferReview>();
    public DbSet<BudgetItem> BudgetItems => Set<BudgetItem>();

    protected override void ConfigureConventions(ModelConfigurationBuilder configurationBuilder)
    {
        if (LegacySqlite)
        {
            configurationBuilder.Properties<DateTimeOffset>().HaveConversion<DateTimeOffsetToBinaryConverter>();
        }
        else
        {
            // timestamptz only takes UTC values; providers sometimes hand back local offsets.
            configurationBuilder.Properties<DateTimeOffset>().HaveConversion<UtcConverter>();
        }

        configurationBuilder.Properties<string>().HaveMaxLength(512);
        configurationBuilder.Properties<Enum>().HaveConversion<string>().HaveMaxLength(32);
    }

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<Account>(e =>
        {
            e.HasIndex(a => new { a.Source, a.ExternalId }).IsUnique();
            e.Property(a => a.Currency).HasMaxLength(16);
            e.HasMany(a => a.Transactions).WithOne(t => t.Account).HasForeignKey(t => t.AccountId).OnDelete(DeleteBehavior.Cascade);
            e.HasMany(a => a.Holdings).WithOne(h => h.Account).HasForeignKey(h => h.AccountId).OnDelete(DeleteBehavior.Cascade);
        });
        modelBuilder.Entity<Transaction>(e =>
        {
            e.HasIndex(t => new { t.AccountId, t.ExternalId }).IsUnique();
            e.HasIndex(t => t.Date);
            e.Property(t => t.Description).HasMaxLength(1024);
        });
        modelBuilder.Entity<BalanceSnapshot>(e =>
        {
            e.HasIndex(s => new { s.AccountId, s.Date }).IsUnique();
            e.HasOne<Account>().WithMany().HasForeignKey(s => s.AccountId).OnDelete(DeleteBehavior.Cascade);
        });
        modelBuilder.Entity<NetWorthSnapshot>(e => e.HasIndex(s => s.Date).IsUnique());
        modelBuilder.Entity<Loan>().Property(l => l.Notes).HasMaxLength(2048);
        modelBuilder.Entity<ManualAsset>(e =>
        {
            e.Property(a => a.Notes).HasMaxLength(2048);
            e.HasMany(a => a.History).WithOne().HasForeignKey(v => v.ManualAssetId).OnDelete(DeleteBehavior.Cascade);
        });
        modelBuilder.Entity<Credential>(e =>
        {
            e.HasIndex(c => c.Kind).IsUnique();
            e.Property(c => c.LastSyncError).HasMaxLength(2048);
            e.Property(c => c.Ciphertext).HasMaxLength(16384);
        });
        modelBuilder.Entity<WalletAddress>(e =>
        {
            e.HasIndex(w => new { w.Chain, w.Address }).IsUnique();
            e.Property(w => w.LastSyncError).HasMaxLength(2048);
        });
        modelBuilder.Entity<AppSetting>().HasKey(s => s.Key);
        modelBuilder.Entity<VaultRecord>(e =>
        {
            e.ToTable("Vault");
            e.Property(v => v.Id).ValueGeneratedNever();
            e.Property(v => v.Salt).HasMaxLength(64);
            e.Property(v => v.Check).HasMaxLength(256);
        });
        modelBuilder.Entity<BudgetItem>(e =>
        {
            e.Property(b => b.Name).HasMaxLength(120);
            e.Property(b => b.Group).HasMaxLength(60);
            e.Property(b => b.Category).HasMaxLength(60);
            e.Property(b => b.Match).HasMaxLength(120);
            e.Property(b => b.Note).HasMaxLength(500);
        });
        modelBuilder.Entity<TransferReview>(e =>
        {
            e.HasIndex(r => r.TransactionId).IsUnique();
            e.HasIndex(r => r.Status);
            e.HasOne<Transaction>().WithMany().HasForeignKey(r => r.TransactionId).OnDelete(DeleteBehavior.Cascade);
        });
    }
}

internal sealed class UtcConverter() : ValueConverter<DateTimeOffset, DateTimeOffset>(v => v.ToUniversalTime(), v => v);

/// <summary>Read-only view of the old SQLite vault, for <see cref="LegacyImport"/>.</summary>
internal sealed class LegacySqliteContext(DbContextOptions<FinanceDbContext> options) : FinanceDbContext(options)
{
    protected override bool LegacySqlite => true;
}
