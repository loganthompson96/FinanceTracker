using FinanceTracker.Infrastructure.Data;
using Npgsql;

namespace FinanceTracker.Tests;

/// <summary>
/// A fresh, empty Postgres database for one test class, dropped afterwards. The server comes from
/// TEST_DATABASE_URL, which `make test` sets after starting a throwaway Postgres.
/// </summary>
public sealed class TestDatabase : IDisposable
{
    private readonly string _admin;
    private readonly string _name = "ft_test_" + Guid.NewGuid().ToString("N");

    public TestDatabase()
    {
        var url = Environment.GetEnvironmentVariable("TEST_DATABASE_URL");
        if (string.IsNullOrWhiteSpace(url))
        {
            throw new InvalidOperationException("TEST_DATABASE_URL is not set. Run the tests with `make test`, which starts a throwaway Postgres.");
        }

        _admin = DatabaseConfig.FromUrl(url);
        Execute($"CREATE DATABASE \"{_name}\"");
        ConnectionString = new NpgsqlConnectionStringBuilder(_admin) { Database = _name }.ConnectionString;
    }

    public string ConnectionString { get; }

    private void Execute(string sql)
    {
        using var connection = new NpgsqlConnection(_admin);
        connection.Open();
        using var command = connection.CreateCommand();
#pragma warning disable CA2100 // the database name is generated above
        command.CommandText = sql;
#pragma warning restore CA2100
        command.ExecuteNonQuery();
    }

    public void Dispose()
    {
        NpgsqlConnection.ClearAllPools();
        Execute($"DROP DATABASE IF EXISTS \"{_name}\" WITH (FORCE)");
    }
}
