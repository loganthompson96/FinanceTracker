using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using FinanceTracker.Infrastructure.Data;
using FinanceTracker.Infrastructure.Demo;
using FinanceTracker.Infrastructure.Security;
using FinanceTracker.Tests;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;

namespace FinanceTracker.Api.Tests;

public sealed class DemoFactory : WebApplicationFactory<Program>
{
    public TestDatabase Database { get; } = new();

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseEnvironment("Testing");
        builder.UseSetting("ConnectionStrings:Finance", Database.ConnectionString);
        builder.UseSetting("Demo:Enabled", "true");
    }

    protected override void Dispose(bool disposing)
    {
        base.Dispose(disposing);
        if (disposing)
        {
            Database.Dispose();
        }
    }
}

public sealed class DemoTests(DemoFactory factory) : IClassFixture<DemoFactory>
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private HttpClient Client()
    {
        var client = factory.CreateClient(new WebApplicationFactoryClientOptions { BaseAddress = new Uri("https://localhost") });
        client.DefaultRequestHeaders.Add("X-Requested-With", "FinanceTracker");
        return client;
    }

    [Fact]
    public async Task Demo_is_open_without_a_password_and_has_data()
    {
        var client = Client();
        var status = await client.GetFromJsonAsync<JsonElement>("/api/vault/status", Ct);
        Assert.True(status.GetProperty("authenticated").GetBoolean());
        Assert.True(status.GetProperty("demo").GetBoolean());

        var accounts = await client.GetFromJsonAsync<JsonElement>("/api/accounts", Ct);
        Assert.True(accounts.GetArrayLength() >= 6);
        var dashboard = await client.GetFromJsonAsync<JsonElement>("/api/dashboard", Ct);
        Assert.True(dashboard.GetProperty("history").GetArrayLength() > 300);
    }

    [Fact]
    public async Task Fbtc_counts_as_crypto_and_as_bitcoin()
    {
        var client = Client();
        var accounts = (await client.GetFromJsonAsync<JsonElement>("/api/accounts", Ct)).EnumerateArray().ToList();
        var brokerage = accounts.Single(a => a.GetProperty("name").GetString() == "Individual");
        var fbtc = brokerage.GetProperty("fbtcValue").GetDecimal();
        Assert.Equal(3_380m, fbtc);
        Assert.InRange(brokerage.GetProperty("btcAmount").GetDecimal(), 0.034m, 0.035m);

        var netWorth = (await client.GetFromJsonAsync<JsonElement>("/api/dashboard", Ct)).GetProperty("netWorth");
        decimal Bucket(string name) => netWorth.GetProperty("breakdown").EnumerateArray()
            .Single(b => b.GetProperty("category").GetString() == name).GetProperty("assets").GetDecimal();
        decimal Balances(string type) => accounts.Where(a => a.GetProperty("type").GetString() == type).Sum(a => a.GetProperty("balance").GetDecimal());
        Assert.Equal(Balances("Brokerage") - fbtc, Bucket("Brokerage"));
        Assert.Equal(Balances("CryptoExchange") + Balances("CryptoWallet") + fbtc, Bucket("Crypto"));

        var investments = await client.GetFromJsonAsync<JsonElement>("/api/investments", Ct);
        var holding = investments.EnumerateArray().SelectMany(a => a.GetProperty("holdings").EnumerateArray())
            .Single(h => h.GetProperty("symbol").GetString() == "FBTC");
        Assert.Equal("BTC", holding.GetProperty("underlyingSymbol").GetString());
    }

    [Theory]
    [InlineData("POST", "/api/accounts")]
    [InlineData("POST", "/api/sync")]
    [InlineData("POST", "/api/vault/change-password")]
    [InlineData("PUT", "/api/vault/settings")]
    [InlineData("POST", "/api/connections/simplefin")]
    public async Task Demo_refuses_changes(string method, string path)
    {
        using var request = new HttpRequestMessage(new HttpMethod(method), path) { Content = JsonContent.Create(new { }) };
        var response = await Client().SendAsync(request, Ct);
        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
    }

    [Fact]
    public async Task Lock_does_not_lock_the_shared_demo()
    {
        var client = Client();
        Assert.Equal(HttpStatusCode.NoContent, (await client.PostAsync("/api/vault/lock", null, Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/api/dashboard", Ct)).StatusCode);
    }

    [Fact]
    public async Task Demo_reset_refuses_a_database_with_a_real_vault()
    {
        using var database = new TestDatabase();
        var options = new DbContextOptionsBuilder<FinanceDbContext>().UseNpgsql(database.ConnectionString).Options;
        await using var db = new FinanceDbContext(options);
        await db.Database.MigrateAsync(Ct);

        var vault = new VaultService(new VaultKeyHolder(TimeProvider.System), new Factory(options), TimeProvider.System, NullLogger<VaultService>.Instance);
        Assert.True((await vault.SetupAsync("a real owner's password", Ct)).Success);

        await Assert.ThrowsAsync<InvalidOperationException>(() => DemoData.ResetAsync(db, TimeProvider.System, Ct));
        Assert.Equal(1, await db.Vault.CountAsync(Ct));
        vault.Dispose();
    }

    private sealed class Factory(DbContextOptions<FinanceDbContext> options) : IDbContextFactory<FinanceDbContext>
    {
        public FinanceDbContext CreateDbContext() => new(options);
    }
}
