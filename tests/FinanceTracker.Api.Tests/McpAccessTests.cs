using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using FinanceTracker.Api.Security;
using FinanceTracker.Core.Domain;
using FinanceTracker.Infrastructure.Data;
using Microsoft.Extensions.DependencyInjection;

namespace FinanceTracker.Api.Tests;

public sealed class McpAccessTests : IClassFixture<ApiFactory>
{
    private const string Password = "integration test password";
    private const string Token = "ftmcp_test-token-0123456789abcdefghijklmnop";
    private readonly ApiFactory _factory;

    public McpAccessTests(ApiFactory factory) => _factory = factory;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private async Task<HttpClient> UnlockAndIssueAsync()
    {
        var session = _factory.Session ??= _factory.CreateApiClient();
        var status = await session.GetFromJsonAsync<JsonElement>("/api/vault/status", Ct);
        var state = status.GetProperty("state").GetString();
        if (state != "Unlocked")
        {
            var path = state == "NotInitialized" ? "/api/vault/setup" : "/api/vault/unlock";
            Assert.Equal(HttpStatusCode.NoContent, (await session.PostAsJsonAsync(path, new { password = Password }, Ct)).StatusCode);
        }

        using var scope = _factory.Services.CreateScope();
        await McpAccess.StoreAsync(scope.ServiceProvider.GetRequiredService<FinanceDbContext>(), Token, Ct);
        return session;
    }

    private HttpClient BearerClient(string token)
    {
        var client = _factory.CreateApiClient(csrf: false);
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
        return client;
    }

    [Fact]
    public async Task Token_can_read_finance_data()
    {
        await UnlockAndIssueAsync();
        var client = BearerClient(Token);
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/api/dashboard", Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/api/transactions?search=coffee", Ct)).StatusCode);
        var spending = await client.GetFromJsonAsync<JsonElement>("/api/insights/spending?groupBy=month", Ct);
        Assert.Equal("month", spending.GetProperty("groupBy").GetString());
    }

    [Fact]
    public async Task Wrong_token_is_rejected()
    {
        await UnlockAndIssueAsync();
        var response = await BearerClient(Token + "x").GetAsync("/api/dashboard", Ct);
        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Theory]
    [InlineData("/api/connections")]
    [InlineData("/api/mcp-access")]
    [InlineData("/api/vault/status")]
    [InlineData("/api/transfer-reviews")]
    public async Task Token_cannot_read_outside_finance_data(string path)
    {
        await UnlockAndIssueAsync();
        var response = await BearerClient(Token).GetAsync(path, Ct);
        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
    }

    [Fact]
    public async Task Token_cannot_change_anything()
    {
        await UnlockAndIssueAsync();
        var client = BearerClient(Token);
        client.DefaultRequestHeaders.Add("X-Requested-With", "FinanceTracker");
        Assert.Equal(HttpStatusCode.Forbidden, (await client.PostAsJsonAsync("/api/loans", new { name = "x" }, Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await client.PostAsync("/api/sync/crypto", null, Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await client.PostAsync("/api/vault/lock", null, Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await client.PostAsJsonAsync("/api/chat", new { messages = new[] { new { role = "user", content = "hi" } } }, Ct)).StatusCode);
    }

    [Fact]
    public async Task Token_does_not_work_while_locked()
    {
        var session = await UnlockAndIssueAsync();
        Assert.Equal(HttpStatusCode.NoContent, (await session.PostAsync("/api/vault/lock", null, Ct)).StatusCode);
        var response = await BearerClient(Token).GetAsync("/api/dashboard", Ct);
        Assert.Equal(HttpStatusCode.Locked, response.StatusCode);
    }

    [Fact]
    public async Task Token_can_categorize_only_bank_and_card_transactions()
    {
        await UnlockAndIssueAsync();
        Guid coffee, rent, crypto, mine;
        using (var scope = _factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<FinanceDbContext>();
            var checking = new Account { Name = "Test Checking", Type = AccountType.Checking, Source = AccountSource.Manual };
            var exchange = new Account { Name = "Test Exchange", Type = AccountType.CryptoExchange, Source = AccountSource.Manual };
            db.Accounts.AddRange(checking, exchange);
            var t1 = new Transaction { AccountId = checking.Id, ExternalId = "c1", Description = "BLUE BOTTLE COFFEE", Amount = -6m, Date = new DateOnly(2026, 12, 1) };
            var t2 = new Transaction { AccountId = checking.Id, ExternalId = "c2", Description = "RENT PAYMENT", Amount = -1500m, Date = new DateOnly(2026, 12, 1) };
            var t3 = new Transaction { AccountId = exchange.Id, ExternalId = "x1", Description = "Bought BTC", Amount = -100m, Date = new DateOnly(2026, 12, 1) };
            var t4 = new Transaction { AccountId = checking.Id, ExternalId = "c3", Description = "VENMO", Amount = -20m, Date = new DateOnly(2026, 12, 2), Category = "Gifts", CategoryIsManual = true };
            db.Transactions.AddRange(t1, t2, t3, t4);
            await db.SaveChangesAsync(Ct);
            (coffee, rent, crypto, mine) = (t1.Id, t2.Id, t3.Id, t4.Id);
        }

        var client = BearerClient(Token);
        var list = await client.GetFromJsonAsync<JsonElement>("/api/categorize/transactions?includeCategorized=true&limit=200", Ct);
        var ids = list.GetProperty("items").EnumerateArray().Select(i => i.GetProperty("id").GetGuid()).ToList();
        Assert.Contains(coffee, ids);
        Assert.DoesNotContain(crypto, ids);
        Assert.DoesNotContain(mine, ids);

        var response = await client.PostAsJsonAsync("/api/categorize", new
        {
            items = new object[]
            {
                new { transactionId = coffee, category = "dining" },
                new { transactionId = rent, category = "Made Up Category" },
                new { transactionId = crypto, category = "Investing" },
                new { transactionId = mine, category = "Shopping" },
            },
            createRules = true,
        }, Ct);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var result = await response.Content.ReadFromJsonAsync<JsonElement>(Ct);
        Assert.Equal(1, result.GetProperty("updated").GetInt32());
        Assert.Equal(1, result.GetProperty("rulesAdded").GetInt32());
        Assert.Equal(3, result.GetProperty("skipped").GetArrayLength());

        using var check = _factory.Services.CreateScope();
        var verify = check.ServiceProvider.GetRequiredService<FinanceDbContext>();
        Assert.Equal("Dining", (await verify.Transactions.FindAsync([coffee], Ct))!.Category);
        Assert.Null((await verify.Transactions.FindAsync([rent], Ct))!.Category);
        Assert.Null((await verify.Transactions.FindAsync([crypto], Ct))!.Category);
        Assert.Equal("Gifts", (await verify.Transactions.FindAsync([mine], Ct))!.Category);
    }

    [Fact]
    public async Task Token_cannot_use_other_write_endpoints()
    {
        await UnlockAndIssueAsync();
        var client = BearerClient(Token);
        Assert.Equal(HttpStatusCode.Forbidden, (await client.PatchAsJsonAsync($"/api/transactions/{Guid.NewGuid()}", new { category = "Dining" }, Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await client.PostAsJsonAsync("/api/category-rules", new { pattern = "xx", category = "Dining" }, Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await client.DeleteAsync("/api/categorize", Ct)).StatusCode);
    }
}
