using System.Text;
using System.Text.Json.Serialization;
using System.Threading.RateLimiting;
using FinanceTracker.Api.Endpoints;
using FinanceTracker.Api.Security;
using FinanceTracker.Infrastructure;
using FinanceTracker.Infrastructure.Data;
using FinanceTracker.Infrastructure.Security;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.HttpOverrides;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

var builder = WebApplication.CreateBuilder(args);

// One-time copy of the old local vault into Postgres: `make import-local`.
if (args is ["import-local", ..])
{
    var dataDirectory = args.Length > 1 ? args[1] : new VaultOptions().ResolveDataDirectory();
    return await LegacyImport.RunAsync(DatabaseConfig.Resolve(builder.Configuration), dataDirectory, ReadPassword, Console.Out, CancellationToken.None);
}

// On Render: plain HTTP on $PORT behind Render's TLS proxy. Locally: HTTPS on 127.0.0.1 (appsettings.Development.json).
var hosting = HostingOptions.FromConfiguration(builder.Configuration);
if (hosting.Port is { } port)
{
    builder.WebHost.UseUrls($"http://0.0.0.0:{port}");
}

if (hosting.BehindProxy)
{
    // Render's proxy sets the Host header; the origin check below keeps cross-site requests out.
    builder.Configuration["AllowedHosts"] = "*";
    builder.Services.Configure<ForwardedHeadersOptions>(o =>
    {
        o.ForwardedHeaders = ForwardedHeaders.XForwardedFor | ForwardedHeaders.XForwardedProto;
        o.KnownIPNetworks.Clear();
        o.KnownProxies.Clear();
    });
}

builder.Services.AddSingleton(hosting);

builder.Services.AddFinanceInfrastructure(builder.Configuration);
builder.Services.AddProblemDetails();
builder.Services.AddValidation();
builder.Services.AddOpenApi();
builder.Services.ConfigureHttpJsonOptions(o =>
{
    o.SerializerOptions.Converters.Add(new JsonStringEnumConverter());
    o.SerializerOptions.DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull;
});

// Nothing in this app relies on persisted Data Protection keys; keep them in memory only so no
// key material is ever written to ~/.aspnet unencrypted.
builder.Services.Configure<FinanceTracker.Api.Chat.ChatOptions>(builder.Configuration.GetSection("Chat"));
builder.Services.AddSingleton<FinanceTracker.Api.Chat.ClaudeCodeChat>();

builder.Services.AddDataProtection().UseEphemeralDataProtectionProvider();

builder.Services.AddRateLimiter(o =>
{
    o.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
    // Per client address, so someone else guessing passwords doesn't use up your attempts.
    o.AddPolicy("vault", context => RateLimitPartition.GetFixedWindowLimiter(
        context.Connection.RemoteIpAddress?.ToString() ?? "unknown",
        _ => new FixedWindowRateLimiterOptions { PermitLimit = 5, Window = TimeSpan.FromMinutes(1), QueueLimit = 0 }));
    o.AddFixedWindowLimiter("sync", w =>
    {
        w.PermitLimit = 6;
        w.Window = TimeSpan.FromMinutes(1);
        w.QueueLimit = 0;
    });
    o.AddFixedWindowLimiter("chat", w =>
    {
        w.PermitLimit = 10;
        w.Window = TimeSpan.FromMinutes(1);
        w.QueueLimit = 0;
    });
});

builder.WebHost.ConfigureKestrel(k =>
{
    k.AddServerHeader = false;
    k.Limits.MaxRequestBodySize = 10 * 1024 * 1024;
});

FinanceTracker.Api.Security.McpAccess.KeychainAccount = builder.Configuration["Mcp:KeychainAccount"] ?? "default";

var app = builder.Build();

await using (var scope = app.Services.CreateAsyncScope())
{
    var db = scope.ServiceProvider.GetRequiredService<FinanceDbContext>();
    await db.Database.MigrateAsync();

    // Public demo: fresh fictional data on every start, already unlocked.
    if (app.Services.GetRequiredService<IOptions<FinanceTracker.Infrastructure.Demo.DemoOptions>>().Value.Enabled)
    {
        var key = await FinanceTracker.Infrastructure.Demo.DemoData.ResetAsync(db, app.Services.GetRequiredService<TimeProvider>(), CancellationToken.None);
        app.Services.GetRequiredService<VaultKeyHolder>().Set(key);
        app.Logger.LogInformation("Demo mode: seeded fictional data; changes are turned off");
    }
}

app.Services.GetRequiredService<VaultKeyHolder>().IdleLockMinutes =
    app.Services.GetRequiredService<IOptions<VaultOptions>>().Value.IdleLockMinutes;

if (hosting.BehindProxy)
{
    app.UseForwardedHeaders();
}

app.UseExceptionHandler();
app.UseStatusCodePages();
app.UseHsts();
app.UseMiddleware<SecurityHeadersMiddleware>();
app.UseMiddleware<ApiGuardMiddleware>();
app.UseRateLimiter();
app.UseDefaultFiles();
app.UseStaticFiles(new StaticFileOptions
{
    // Vite fingerprints /assets/* file names, so they can be cached forever. index.html must always be
    // revalidated, otherwise the browser keeps loading an old UI after an update.
    OnPrepareResponse = ctx => ctx.Context.Response.Headers.CacheControl =
        ctx.Context.Request.Path.StartsWithSegments("/assets") ? "public, max-age=31536000, immutable" : "no-cache",
});

if (app.Environment.IsDevelopment())
{
    app.MapOpenApi().RequireRateLimiting("sync");
}

app.MapGet("/health", () => Results.Text("ok"));

var api = app.MapGroup("/api");
api.MapVaultEndpoints();
api.MapDashboardEndpoints();
api.MapAccountEndpoints();
api.MapTransactionEndpoints();
api.MapLoanEndpoints();
api.MapBudgetEndpoints();
api.MapDebtEndpoints();
api.MapManualAssetEndpoints();
api.MapConnectionEndpoints();
api.MapImportEndpoints();
api.MapTransferReviewEndpoints();
api.MapInsightEndpoints();
api.MapChatEndpoints();
api.MapCategorizeEndpoints();

app.MapFallback("/api/{**rest}", () => Results.NotFound());
app.MapFallbackToFile("index.html", new StaticFileOptions
{
    OnPrepareResponse = ctx => ctx.Context.Response.Headers.CacheControl = "no-cache",
});

await app.RunAsync();
return 0;

static string ReadPassword()
{
    Console.Write("Master password: ");
    var password = new StringBuilder();
    while (Console.ReadKey(intercept: true) is var key && key.Key != ConsoleKey.Enter)
    {
        if (key.Key == ConsoleKey.Backspace)
        {
            if (password.Length > 0) password.Length--;
        }
        else if (!char.IsControl(key.KeyChar))
        {
            password.Append(key.KeyChar);
        }
    }

    Console.WriteLine();
    return password.ToString();
}

public partial class Program;
