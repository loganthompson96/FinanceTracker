using System.Net;
using FinanceTracker.Api.Security;
using Microsoft.Extensions.Configuration;

namespace FinanceTracker.Api.Tests;

public sealed class HostingTests(ApiFactory factory) : IClassFixture<ApiFactory>
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static HostingOptions FromSettings(Dictionary<string, string?> settings) =>
        HostingOptions.FromConfiguration(new ConfigurationBuilder().AddInMemoryCollection(settings).Build());

    [Fact]
    public async Task Health_check_answers_without_a_session()
    {
        var response = await factory.CreateApiClient(csrf: false).GetAsync("/health", Ct);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    [Fact]
    public void On_render_the_public_origin_is_allowed_and_others_are_not()
    {
        var hosting = FromSettings(new()
        {
            ["RENDER"] = "true",
            ["PORT"] = "10000",
            ["RENDER_EXTERNAL_URL"] = "https://finance-tracker.onrender.com",
        });

        Assert.True(hosting.BehindProxy);
        Assert.Equal(10000, hosting.Port);
        Assert.True(hosting.IsAllowedOrigin("https://finance-tracker.onrender.com"));
        Assert.False(hosting.IsAllowedOrigin("https://localhost:5443"));
        Assert.False(hosting.IsAllowedOrigin("http://finance-tracker.onrender.com"));
        Assert.False(hosting.IsAllowedOrigin("https://evil.onrender.com"));
        Assert.False(hosting.IsAllowedOrigin("null"));
    }

    [Fact]
    public void Locally_only_loopback_origins_are_allowed()
    {
        var hosting = FromSettings([]);
        Assert.False(hosting.BehindProxy);
        Assert.Null(hosting.Port);
        Assert.True(hosting.IsAllowedOrigin("https://127.0.0.1:5443"));
        Assert.False(hosting.IsAllowedOrigin("https://finance-tracker.onrender.com"));
    }
}
