using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;

namespace FinanceTracker.Infrastructure.Data;

/// <summary>Used only by `dotnet ef` to build migrations; never touches the real database.</summary>
internal sealed class DesignTimeFactory : IDesignTimeDbContextFactory<FinanceDbContext>
{
    public FinanceDbContext CreateDbContext(string[] args) =>
        new(new DbContextOptionsBuilder<FinanceDbContext>().UseNpgsql("Host=localhost;Database=design-time").Options);
}
