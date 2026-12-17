using FinanceTracker.Infrastructure.Security;

namespace FinanceTracker.Api.Security;

public static class SessionCookie
{
    /// <summary>__Host- prefix forces Secure, Path=/ and no Domain, so the cookie can't be scoped elsewhere.</summary>
    public const string Name = "__Host-ft-session";

    public const string CsrfHeader = "X-Requested-With";
    public const string CsrfHeaderValue = "FinanceTracker";

    public static void Issue(HttpResponse response, string token) =>
        response.Cookies.Append(Name, token, new CookieOptions
        {
            HttpOnly = true,
            Secure = true,
            SameSite = SameSiteMode.Strict,
            Path = "/",
            IsEssential = true,
        });

    public static void Clear(HttpResponse response) =>
        response.Cookies.Delete(Name, new CookieOptions { Secure = true, SameSite = SameSiteMode.Strict, Path = "/" });
}

/// <summary>Security headers for every response.</summary>
public sealed class SecurityHeadersMiddleware(RequestDelegate next)
{
    private const string Csp =
        "default-src 'self'; script-src 'self'; style-src 'self' 'unsafe-inline'; img-src 'self' data:; font-src 'self'; " +
        "connect-src 'self'; frame-ancestors 'none'; base-uri 'none'; form-action 'self'; object-src 'none'";

    public Task InvokeAsync(HttpContext context)
    {
        context.Response.OnStarting(() =>
        {
            var h = context.Response.Headers;
            h.ContentSecurityPolicy = Csp;
            h.XContentTypeOptions = "nosniff";
            h.XFrameOptions = "DENY";
            h["Referrer-Policy"] = "no-referrer";
            h["Cross-Origin-Opener-Policy"] = "same-origin";
            h["Cross-Origin-Resource-Policy"] = "same-origin";
            h["Permissions-Policy"] = "camera=(), microphone=(), geolocation=(), payment=()";
            if (context.Request.Path.StartsWithSegments("/api"))
            {
                h.CacheControl = "no-store";
            }

            return Task.CompletedTask;
        });
        return next(context);
    }
}

/// <summary>
/// Guards /api: a valid in-memory session is required (except the vault bootstrap routes), unsafe methods
/// must carry the custom CSRF header, and cross-origin requests are rejected outright.
/// </summary>
public sealed class ApiGuardMiddleware(RequestDelegate next, VaultKeyHolder keys, HostingOptions hosting,
    Microsoft.Extensions.Options.IOptions<FinanceTracker.Infrastructure.Demo.DemoOptions> demo)
{
    private static readonly string[] PublicPaths = ["/api/vault/status", "/api/vault/setup", "/api/vault/unlock"];

    /// <summary>In the demo, lock and heartbeat do nothing (everyone shares one unlocked copy).</summary>
    private static readonly string[] DemoNoOps = ["/api/vault/lock", "/api/vault/heartbeat"];

    /// <summary>POSTs that only read, so they work in the demo.</summary>
    private static readonly string[] DemoReadOnlyPosts = ["/api/budget/parse"];

    public async Task InvokeAsync(HttpContext context)
    {
        var request = context.Request;
        if (!request.Path.StartsWithSegments("/api"))
        {
            await next(context);
            return;
        }

        if (request.Headers.Origin is { Count: > 0 } origin && !hosting.IsAllowedOrigin(origin.ToString()))
        {
            context.Response.StatusCode = StatusCodes.Status403Forbidden;
            return;
        }

        // Claude's MCP server: read-only bearer token, no cookie, and it doesn't keep the vault awake.
        if (McpAccess.BearerToken(request) is { } bearer)
        {
            if (!McpAccess.IsAllowed(request))
            {
                context.Response.StatusCode = StatusCodes.Status403Forbidden;
                await context.Response.WriteAsJsonAsync(new { title = "This token is read-only." });
                return;
            }

            if (!keys.IsUnlocked)
            {
                context.Response.StatusCode = StatusCodes.Status423Locked;
                await context.Response.WriteAsJsonAsync(new { title = "FinanceTracker is locked. Unlock it in your browser." });
                return;
            }

            var db = context.RequestServices.GetRequiredService<FinanceTracker.Infrastructure.Data.FinanceDbContext>();
            if (!await McpAccess.ValidateAsync(bearer, db, context.RequestAborted))
            {
                context.Response.StatusCode = StatusCodes.Status401Unauthorized;
                await context.Response.WriteAsJsonAsync(new { title = "Invalid or revoked token. Re-enable Claude access in Settings." });
                return;
            }

            await RunAsync(context);
            return;
        }

        var unsafeMethod = !(HttpMethods.IsGet(request.Method) || HttpMethods.IsHead(request.Method) || HttpMethods.IsOptions(request.Method));
        if (unsafeMethod && request.Headers[SessionCookie.CsrfHeader] != SessionCookie.CsrfHeaderValue)
        {
            context.Response.StatusCode = StatusCodes.Status403Forbidden;
            await context.Response.WriteAsJsonAsync(new { title = "Missing CSRF header." });
            return;
        }

        if (demo.Value.Enabled)
        {
            await DemoAsync(context, unsafeMethod);
            return;
        }

        var isPublic = PublicPaths.Any(p => request.Path.Equals(p, StringComparison.OrdinalIgnoreCase));
        if (!isPublic)
        {
            if (!keys.IsUnlocked)
            {
                context.Response.StatusCode = StatusCodes.Status423Locked;
                await context.Response.WriteAsJsonAsync(new { title = "Vault is locked." });
                return;
            }

            if (!keys.ValidateSession(request.Cookies[SessionCookie.Name]))
            {
                context.Response.StatusCode = StatusCodes.Status401Unauthorized;
                await context.Response.WriteAsJsonAsync(new { title = "Session expired. Unlock again." });
                return;
            }

            keys.Touch();
        }

        await RunAsync(context);
    }

    /// <summary>The public demo: fictional data that anyone may read, and no changes at all.</summary>
    private async Task DemoAsync(HttpContext context, bool unsafeMethod)
    {
        var path = context.Request.Path;
        if (unsafeMethod && DemoNoOps.Any(p => path.Equals(p, StringComparison.OrdinalIgnoreCase)))
        {
            context.Response.StatusCode = StatusCodes.Status204NoContent;
            return;
        }

        if (unsafeMethod && !DemoReadOnlyPosts.Any(p => path.Equals(p, StringComparison.OrdinalIgnoreCase)))
        {
            context.Response.StatusCode = StatusCodes.Status403Forbidden;
            await context.Response.WriteAsJsonAsync(new { title = "This is a read-only demo with fictional data, so changes are turned off." });
            return;
        }

        await RunAsync(context);
    }

    private async Task RunAsync(HttpContext context)
    {
        try
        {
            await next(context);
        }
        catch (VaultLockedException) when (!context.Response.HasStarted)
        {
            context.Response.StatusCode = StatusCodes.Status423Locked;
            await context.Response.WriteAsJsonAsync(new { title = "Vault is locked." });
        }
    }
}
