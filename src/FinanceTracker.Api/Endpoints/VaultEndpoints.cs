using System.ComponentModel.DataAnnotations;
using System.Globalization;
using FinanceTracker.Api.Security;
using FinanceTracker.Core.Domain;
using FinanceTracker.Infrastructure.Data;
using FinanceTracker.Infrastructure.Security;
using Microsoft.EntityFrameworkCore;

namespace FinanceTracker.Api.Endpoints;

public sealed record PasswordRequest
{
    [Required, StringLength(1024)] public required string Password { get; init; }
}

public sealed record ChangePasswordRequest
{
    [Required, StringLength(1024)] public required string CurrentPassword { get; init; }
    [Required, StringLength(1024)] public required string NewPassword { get; init; }
}

public sealed record SettingsRequest
{
    [Range(1, 240)] public int IdleLockMinutes { get; init; }
}

public static class VaultEndpoints
{
    private const string IdleLockSetting = "IdleLockMinutes";

    public static void MapVaultEndpoints(this RouteGroupBuilder api)
    {
        var vault = api.MapGroup("/vault");

        vault.MapGet("/status", async (VaultService service, VaultKeyHolder keys, HttpRequest request,
            Microsoft.Extensions.Options.IOptions<FinanceTracker.Infrastructure.Demo.DemoOptions> demo, CancellationToken ct) =>
        {
            var state = await service.GetStateAsync(ct);
            return new
            {
                State = state,
                Authenticated = state == VaultState.Unlocked && (demo.Value.Enabled || keys.ValidateSession(request.Cookies[SessionCookie.Name])),
                Demo = demo.Value.Enabled,
                keys.IdleLockMinutes,
                VaultService.MinPasswordLength,
            };
        });

        vault.MapPost("/setup", async (PasswordRequest body, VaultService service, VaultKeyHolder keys, HttpResponse response, CancellationToken ct) =>
        {
            var result = await service.SetupAsync(body.Password, ct);
            if (!result.Success)
            {
                return Results.Problem(result.Error, statusCode: StatusCodes.Status400BadRequest);
            }

            SessionCookie.Issue(response, keys.CreateSession());
            return Results.NoContent();
        }).RequireRateLimiting("vault");

        vault.MapPost("/unlock", async (PasswordRequest body, VaultService service, VaultKeyHolder keys, IServiceProvider sp, HttpContext http, HttpResponse response, CancellationToken ct) =>
        {
            var client = http.Connection.RemoteIpAddress?.ToString() ?? "unknown";
            var result = await service.UnlockAsync(body.Password, client, ct);
            if (!result.Success)
            {
                if (result.RetryAfter is { } retry)
                {
                    response.Headers.RetryAfter = ((int)Math.Ceiling(retry.TotalSeconds)).ToString(CultureInfo.InvariantCulture);
                    return Results.Problem(result.Error, statusCode: StatusCodes.Status429TooManyRequests);
                }

                return Results.Problem(result.Error, statusCode: StatusCodes.Status401Unauthorized);
            }

            await using (var scope = sp.CreateAsyncScope())
            {
                var db = scope.ServiceProvider.GetRequiredService<FinanceDbContext>();
                var setting = await db.Settings.AsNoTracking().SingleOrDefaultAsync(s => s.Key == IdleLockSetting, ct);
                if (setting is not null && int.TryParse(setting.Value, CultureInfo.InvariantCulture, out var minutes))
                {
                    keys.IdleLockMinutes = minutes;
                }
            }

            SessionCookie.Issue(response, keys.CreateSession());
            return Results.NoContent();
        }).RequireRateLimiting("vault");

        vault.MapPost("/lock", (VaultService service, HttpResponse response) =>
        {
            service.Lock();
            SessionCookie.Clear(response);
            return Results.NoContent();
        });

        vault.MapPost("/heartbeat", () => Results.NoContent());

        vault.MapPost("/change-password", async (ChangePasswordRequest body, VaultService service, VaultKeyHolder keys, HttpResponse response, CancellationToken ct) =>
        {
            var result = await service.ChangePasswordAsync(body.CurrentPassword, body.NewPassword, ct);
            if (!result.Success)
            {
                return Results.Problem(result.Error, statusCode: StatusCodes.Status400BadRequest);
            }

            SessionCookie.Issue(response, keys.CreateSession());
            return Results.NoContent();
        }).RequireRateLimiting("vault");

        vault.MapPut("/settings", async (SettingsRequest body, FinanceDbContext db, VaultKeyHolder keys, CancellationToken ct) =>
        {
            var setting = await db.Settings.SingleOrDefaultAsync(s => s.Key == IdleLockSetting, ct);
            var value = body.IdleLockMinutes.ToString(CultureInfo.InvariantCulture);
            if (setting is null)
            {
                db.Settings.Add(new AppSetting { Key = IdleLockSetting, Value = value });
            }
            else
            {
                setting.Value = value;
            }

            await db.SaveChangesAsync(ct);
            keys.IdleLockMinutes = body.IdleLockMinutes;
            return Results.NoContent();
        });
    }
}
