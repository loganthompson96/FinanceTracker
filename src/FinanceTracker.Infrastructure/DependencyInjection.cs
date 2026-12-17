using System.Net;
using FinanceTracker.Infrastructure.Data;
using FinanceTracker.Infrastructure.Providers.Chains;
using FinanceTracker.Infrastructure.Providers.Coinbase;
using FinanceTracker.Infrastructure.Providers.Pricing;
using FinanceTracker.Infrastructure.Providers.SimpleFin;
using FinanceTracker.Infrastructure.Security;
using FinanceTracker.Infrastructure.Services;
using FinanceTracker.Infrastructure.Sync;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Http.Resilience;

namespace FinanceTracker.Infrastructure;

public static class DependencyInjection
{
    public static IServiceCollection AddFinanceInfrastructure(this IServiceCollection services, IConfiguration configuration)
    {
        services.Configure<VaultOptions>(configuration.GetSection(VaultOptions.SectionName));
        services.Configure<Demo.DemoOptions>(configuration.GetSection(Demo.DemoOptions.SectionName));
        services.AddSingleton(TimeProvider.System);
        services.AddSingleton<VaultKeyHolder>();
        services.AddSingleton<VaultService>();

        // The database is reachable while locked (the vault needs it to check the password); the API refuses
        // data requests until unlock, and the credentials stay sealed with a key that exists only in memory.
        var connectionString = DatabaseConfig.Resolve(configuration);
        services.AddDbContextFactory<FinanceDbContext>(options => options.UseNpgsql(connectionString));
        services.AddScoped(sp => sp.GetRequiredService<IDbContextFactory<FinanceDbContext>>().CreateDbContext());

        services.AddScoped<CredentialStore>();
        services.AddScoped<SummaryService>();
        services.AddScoped<BudgetService>();
        services.AddScoped<SyncService>();
        services.AddSingleton<IPriceService, CoinbaseRatesPriceService>();
        services.AddSingleton<Providers.Staking.StakingRateService>();
        services.AddHostedService<BackgroundJobs>();

        AddClient<SimpleFinClient>(services, SimpleFinClient.HttpClientName, TimeSpan.FromSeconds(90));
        AddClient<CoinbaseClient>(services, CoinbaseClient.HttpClientName, TimeSpan.FromSeconds(30));
        AddClient<EvmProvider>(services, EvmProvider.HttpClientName, TimeSpan.FromSeconds(30));
        AddClient<BitcoinProvider>(services, BitcoinProvider.HttpClientName, TimeSpan.FromSeconds(30));
        AddClient<DogecoinProvider>(services, DogecoinProvider.HttpClientName, TimeSpan.FromSeconds(30));
        AddClient<SolanaProvider>(services, SolanaProvider.HttpClientName, TimeSpan.FromSeconds(30));
        services.AddHttpClient(CoinbaseRatesPriceService.HttpClientName, ConfigureClient).AddStandardResilienceHandler();

        services.AddTransient<IChainProvider>(sp => sp.GetRequiredService<EvmProvider>());
        services.AddTransient<IChainProvider>(sp => sp.GetRequiredService<BitcoinProvider>());
        services.AddTransient<IChainProvider>(sp => sp.GetRequiredService<DogecoinProvider>());
        services.AddTransient<IChainProvider>(sp => sp.GetRequiredService<SolanaProvider>());
        return services;
    }

    private static void AddClient<TClient>(IServiceCollection services, string name, TimeSpan totalTimeout)
        where TClient : class
    {
        services.AddHttpClient<TClient>(name, ConfigureClient)
            .ConfigurePrimaryHttpMessageHandler(() => new SocketsHttpHandler
            {
                // Never follow redirects automatically: a redirect could carry Basic-auth credentials elsewhere.
                AllowAutoRedirect = false,
                AutomaticDecompression = DecompressionMethods.All,
                PooledConnectionLifetime = TimeSpan.FromMinutes(5),
            })
            .AddStandardResilienceHandler(o =>
            {
                o.TotalRequestTimeout.Timeout = totalTimeout;
                o.AttemptTimeout.Timeout = TimeSpan.FromSeconds(Math.Min(30, totalTimeout.TotalSeconds));
                o.CircuitBreaker.SamplingDuration = TimeSpan.FromSeconds(Math.Max(60, totalTimeout.TotalSeconds * 2));
                o.Retry.MaxRetryAttempts = 2;
            });
    }

    private static void ConfigureClient(HttpClient client)
    {
        client.DefaultRequestHeaders.UserAgent.ParseAdd("FinanceTracker/1.0 (personal)");
        client.DefaultRequestHeaders.Accept.ParseAdd("application/json");
        client.Timeout = Timeout.InfiniteTimeSpan; // governed by the resilience pipeline
    }
}
