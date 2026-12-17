using Microsoft.Extensions.Configuration;
using Npgsql;

namespace FinanceTracker.Infrastructure.Data;

/// <summary>Finds the Postgres connection string: <c>ConnectionStrings:Finance</c> locally, <c>DATABASE_URL</c> on Render.</summary>
public static class DatabaseConfig
{
    public static string Resolve(IConfiguration configuration)
    {
        // The explicit setting wins, so a DATABASE_URL left in a shell can't send local runs or tests to production.
        var value = configuration.GetConnectionString("Finance");
        if (string.IsNullOrWhiteSpace(value))
        {
            value = configuration["DATABASE_URL"];
        }

        if (string.IsNullOrWhiteSpace(value))
        {
            throw new InvalidOperationException("No database configured. Set DATABASE_URL, or ConnectionStrings:Finance for local runs.");
        }

        return FromUrl(value);
    }

    /// <summary>
    /// Accepts either an Npgsql connection string or a postgres:// URL like the one Neon shows. URLs that ask for
    /// TLS (sslmode=require, as Neon's do) get full certificate and host name verification.
    /// </summary>
    public static string FromUrl(string value)
    {
        if (!value.StartsWith("postgres://", StringComparison.OrdinalIgnoreCase) && !value.StartsWith("postgresql://", StringComparison.OrdinalIgnoreCase))
        {
            return value;
        }

        var uri = new Uri(value);
        var userInfo = uri.UserInfo.Split(':', 2);
        var builder = new NpgsqlConnectionStringBuilder
        {
            Host = uri.Host,
            Port = uri.Port > 0 ? uri.Port : 5432,
            Database = Uri.UnescapeDataString(uri.AbsolutePath.TrimStart('/')),
            Username = Uri.UnescapeDataString(userInfo[0]),
            Password = userInfo.Length > 1 ? Uri.UnescapeDataString(userInfo[1]) : null,
        };

        foreach (var pair in uri.Query.TrimStart('?').Split('&', StringSplitOptions.RemoveEmptyEntries))
        {
            var parts = pair.Split('=', 2);
            var key = Uri.UnescapeDataString(parts[0]).ToUpperInvariant();
            var setting = parts.Length > 1 ? Uri.UnescapeDataString(parts[1]).ToUpperInvariant() : "";
            switch (key)
            {
                case "SSLMODE" when setting is "REQUIRE" or "VERIFY-FULL" or "VERIFY-CA":
                    builder.SslMode = SslMode.VerifyFull;
                    break;
                case "SSLMODE" when setting is "DISABLE":
                    builder.SslMode = SslMode.Disable;
                    break;
                case "CHANNEL_BINDING" when setting is "REQUIRE":
                    builder.ChannelBinding = ChannelBinding.Require;
                    break;
            }
        }

        return builder.ConnectionString;
    }
}
