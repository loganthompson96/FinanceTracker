using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using FinanceTracker.Tests;

namespace FinanceTracker.Api.Tests;

public sealed class ApiFactory : WebApplicationFactory<Program>
{
    /// <summary>A shared unlocked session, so tests don't trip the unlock rate limit.</summary>
    public HttpClient? Session { get; set; }

    public TestDatabase Database { get; } = new();

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseEnvironment("Testing");
        builder.UseSetting("ConnectionStrings:Finance", Database.ConnectionString);
    }

    public HttpClient CreateApiClient(bool csrf = true)
    {
        var client = CreateClient(new WebApplicationFactoryClientOptions { BaseAddress = new Uri("https://localhost"), HandleCookies = true });
        if (csrf)
        {
            client.DefaultRequestHeaders.Add("X-Requested-With", "FinanceTracker");
        }

        return client;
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

public sealed class ApiTests : IClassFixture<ApiFactory>
{
    private const string Password = "integration test password";
    private readonly ApiFactory _factory;

    public ApiTests(ApiFactory factory) => _factory = factory;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    /// <summary>Unlocks once and shares the session, so the tests don't trip the unlock rate limit.</summary>
    private async Task<HttpClient> UnlockedClientAsync()
    {
        if (_factory.Session is { } session) return session;
        var client = _factory.Session = _factory.CreateApiClient();
        var status = await client.GetFromJsonAsync<JsonElement>("/api/vault/status", Ct);
        var path = status.GetProperty("state").GetString() == "NotInitialized" ? "/api/vault/setup" : "/api/vault/unlock";
        var response = await client.PostAsJsonAsync(path, new { password = Password }, Ct);
        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        return client;
    }

    [Fact]
    public async Task Api_requires_a_session()
    {
        await UnlockedClientAsync();
        var anonymous = _factory.CreateApiClient();
        var response = await anonymous.GetAsync("/api/dashboard", Ct);
        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Fact]
    public async Task Unsafe_requests_without_csrf_header_are_rejected()
    {
        var client = _factory.CreateApiClient(csrf: false);
        var response = await client.PostAsJsonAsync("/api/vault/unlock", new { password = Password }, Ct);
        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
    }

    [Fact]
    public async Task Cross_origin_requests_are_rejected()
    {
        var client = await UnlockedClientAsync();
        using var request = new HttpRequestMessage(HttpMethod.Get, "/api/dashboard");
        request.Headers.Add("Origin", "https://evil.example");
        var response = await client.SendAsync(request, Ct);
        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
    }

    [Fact]
    public async Task Security_headers_are_set()
    {
        var client = _factory.CreateApiClient();
        var response = await client.GetAsync("/api/vault/status", Ct);
        Assert.Contains("default-src 'self'", response.Headers.GetValues("Content-Security-Policy").Single(), StringComparison.Ordinal);
        Assert.Equal("nosniff", response.Headers.GetValues("X-Content-Type-Options").Single());
        Assert.Equal("no-store", response.Headers.CacheControl?.ToString());
    }

    [Fact]
    public async Task Loan_crud_and_schedule()
    {
        var client = await UnlockedClientAsync();
        var create = await client.PostAsJsonAsync("/api/loans", new
        {
            name = "Car", kind = "Auto", currentBalance = 20000, apr = 6, monthlyPayment = 386.66, dueDay = 15,
        }, Ct);
        Assert.Equal(HttpStatusCode.Created, create.StatusCode);
        var loan = await create.Content.ReadFromJsonAsync<JsonElement>(Ct);
        var id = loan.GetProperty("id").GetString();
        Assert.Equal(60, loan.GetProperty("paymentsRemaining").GetInt32());

        var schedule = await client.GetFromJsonAsync<JsonElement>($"/api/loans/{id}/schedule?extra=100", Ct);
        Assert.Equal(13, schedule.GetProperty("monthsSaved").GetInt32());

        var invalid = await client.PostAsJsonAsync("/api/loans", new { name = "", apr = 500, dueDay = 40 }, Ct);
        Assert.Equal(HttpStatusCode.BadRequest, invalid.StatusCode);

        var dashboard = await client.GetFromJsonAsync<JsonElement>("/api/dashboard", Ct);
        Assert.True(dashboard.GetProperty("netWorth").GetProperty("liabilities").GetDecimal() >= 20000m);
    }

    [Fact]
    public async Task Budget_import_summary_and_edit()
    {
        var client = await UnlockedClientAsync();
        const string text = """
            Income:
            Salary = 4600 [Income: PAYROLL]

            Bills:
            Rent = 2100 [Housing]
            Streaming = 15 [Subscriptions; group: Fun]
            Snacks = 20 [NotACategory]

            Due dates:
            Rent due end of month
            """;

        var preview = await client.PostAsJsonAsync("/api/budget/parse", new { text }, Ct);
        var parsed = await preview.Content.ReadFromJsonAsync<JsonElement>(Ct);
        Assert.Equal(4, parsed.GetProperty("items").GetArrayLength());
        Assert.Equal(1, parsed.GetProperty("warnings").GetArrayLength());

        var import = await client.PostAsJsonAsync("/api/budget/import", new { text, replace = true }, Ct);
        Assert.Equal(HttpStatusCode.OK, import.StatusCode);
        Assert.Equal(4, (await import.Content.ReadFromJsonAsync<JsonElement>(Ct)).GetProperty("imported").GetInt32());

        var budget = await client.GetFromJsonAsync<JsonElement>("/api/budget?month=2026-11", Ct);
        Assert.Equal("2026-11", budget.GetProperty("month").GetString());
        var rent = budget.GetProperty("items").EnumerateArray().Single(i => i.GetProperty("name").GetString() == "Rent");
        Assert.Equal("EndOfMonth", rent.GetProperty("dueRule").GetString());
        Assert.Equal("2026-11-30", rent.GetProperty("dueDate").GetString());
        Assert.Equal(0m, rent.GetProperty("actual").GetDecimal());

        var id = rent.GetProperty("id").GetString();
        var update = await client.PutAsJsonAsync($"/api/budget/items/{id}", new { name = "Rent", kind = "Expense", amount = 2200, category = "Housing", dueRule = "DayOfMonth", dueDay = 1 }, Ct);
        Assert.Equal(HttpStatusCode.OK, update.StatusCode);
        var missingDay = await client.PutAsJsonAsync($"/api/budget/items/{id}", new { name = "Rent", kind = "Expense", amount = 2200, dueRule = "DayOfMonth" }, Ct);
        Assert.Equal(HttpStatusCode.BadRequest, missingDay.StatusCode);

        Assert.Equal(HttpStatusCode.BadRequest, (await client.GetAsync("/api/budget?month=November", Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await client.PostAsJsonAsync("/api/budget/import", new { text = "nothing here" }, Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await client.DeleteAsync($"/api/budget/items/{id}", Ct)).StatusCode);
    }

    [Fact]
    public async Task Transactions_flow_filter_returns_a_sum()
    {
        var client = await UnlockedClientAsync();
        var outflow = await client.GetFromJsonAsync<JsonElement>("/api/transactions?flow=out&from=2026-11-01&to=2026-11-30", Ct);
        Assert.Equal(0m, outflow.GetProperty("sum").GetDecimal());
        var plain = await client.GetFromJsonAsync<JsonElement>("/api/transactions", Ct);
        Assert.False(plain.TryGetProperty("sum", out _));
        Assert.Equal(HttpStatusCode.BadRequest, (await client.GetAsync("/api/transactions?flow=sideways", Ct)).StatusCode);
        foreach (var sort in new[] { "date", "amount", "description", "account", "category" })
        {
            Assert.Equal(HttpStatusCode.OK, (await client.GetAsync($"/api/transactions?sort={sort}&dir=asc", Ct)).StatusCode);
        }

        Assert.Equal(HttpStatusCode.BadRequest, (await client.GetAsync("/api/transactions?sort=secret", Ct)).StatusCode);
    }

    [Fact]
    public async Task Debts_show_cards_with_entered_apr_and_payoff()
    {
        var client = await UnlockedClientAsync();
        var created = await client.PostAsJsonAsync("/api/accounts", new { name = "Test card", type = "CreditCard", balance = -1200 }, Ct);
        var id = (await created.Content.ReadFromJsonAsync<JsonElement>(Ct)).GetProperty("id").GetString();

        var before = await client.GetFromJsonAsync<JsonElement>("/api/debts", Ct);
        var card = before.GetProperty("cards").EnumerateArray().Single(c => c.GetProperty("id").GetString() == id);
        Assert.Equal(1200m, card.GetProperty("owed").GetDecimal());
        Assert.False(card.TryGetProperty("apr", out _));
        Assert.True(before.GetProperty("totals").GetProperty("cardsMissingApr").GetInt32() >= 1);

        var put = await client.PutAsJsonAsync($"/api/debts/cards/{id}", new { apr = 24, monthlyPayment = 100 }, Ct);
        Assert.Equal(HttpStatusCode.NoContent, put.StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await client.PutAsJsonAsync($"/api/debts/cards/{id}", new { apr = 500 }, Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await client.PutAsJsonAsync($"/api/debts/cards/{Guid.NewGuid()}", new { apr = 10 }, Ct)).StatusCode);

        var after = await client.GetFromJsonAsync<JsonElement>("/api/debts", Ct);
        card = after.GetProperty("cards").EnumerateArray().Single(c => c.GetProperty("id").GetString() == id);
        Assert.Equal(24m, card.GetProperty("monthlyInterest").GetDecimal());
        Assert.True(card.GetProperty("payoff").GetProperty("paysOff").GetBoolean());
        Assert.Equal("Card", after.GetProperty("ranking")[0].GetProperty("kind").GetString());

        // A 0% promo on $1,000 of it, ending in a year: only $200 is charged interest now.
        var ends = DateOnly.FromDateTime(DateTime.Today).AddYears(1).ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture);
        Assert.Equal(HttpStatusCode.BadRequest, (await client.PutAsJsonAsync($"/api/debts/cards/{id}", new { apr = 24, promoBalance = 1000 }, Ct)).StatusCode);
        var promo = await client.PutAsJsonAsync($"/api/debts/cards/{id}", new { apr = 24, monthlyPayment = 100, promoBalance = 1000, promoApr = 0, promoEndsOn = ends }, Ct);
        Assert.Equal(HttpStatusCode.NoContent, promo.StatusCode);
        var withPromo = await client.GetFromJsonAsync<JsonElement>("/api/debts", Ct);
        card = withPromo.GetProperty("cards").EnumerateArray().Single(c => c.GetProperty("id").GetString() == id);
        Assert.Equal(4m, card.GetProperty("monthlyInterest").GetDecimal());
        Assert.Equal(1000m, card.GetProperty("promo").GetProperty("applies").GetDecimal());
        Assert.True(card.GetProperty("paymentToClearBeforePromoEnds").GetDecimal() > 0);
    }

    [Fact]
    public async Task Invalid_wallet_address_is_rejected()
    {
        var client = await UnlockedClientAsync();
        var response = await client.PostAsJsonAsync("/api/wallets", new { chain = "Ethereum", address = "0x123-not-an-address-at-all" }, Ct);
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Fact]
    public async Task Unknown_api_routes_return_404_not_the_spa()
    {
        var client = await UnlockedClientAsync();
        var response = await client.GetAsync("/api/does-not-exist", Ct);
        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }
}
