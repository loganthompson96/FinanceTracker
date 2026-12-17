using System.Diagnostics;
using System.Runtime.Versioning;
using System.Security.Cryptography;
using System.Text;
using FinanceTracker.Core.Domain;
using FinanceTracker.Infrastructure.Data;
using Microsoft.EntityFrameworkCore;

namespace FinanceTracker.Api.Security;

/// <summary>
/// Access for the local MCP server (so Claude can answer questions about your finances and categorize
/// bank/card transactions).
/// The token is random, stored in the macOS Keychain for the MCP server to read, and only its SHA-256
/// hash is kept (inside the encrypted database). It works only while the vault is unlocked, only for
/// GET requests on the read paths listed below, plus POST /api/categorize (category changes on bank and
/// credit card transactions only, enforced by that endpoint).
/// </summary>
public static class McpAccess
{
    public const string KeychainService = "FinanceTracker-MCP";
    /// <summary>Keychain account name; overridable (Mcp:KeychainAccount) so tests never touch the real entry.</summary>
    public static string KeychainAccount { get; set; } = "default";
    private const string HashKey = "mcp.tokenHash";
    private const string CreatedKey = "mcp.createdAt";
    private const string TokenPrefix = "ftmcp_";

    private static readonly string[] ReadPaths =
    [
        "/api/dashboard", "/api/accounts", "/api/transactions", "/api/categories",
        "/api/loans", "/api/debts", "/api/budget", "/api/investments", "/api/manual-assets", "/api/insights", "/api/categorize/transactions",
    ];

    /// <summary>The one write the token may make: setting categories on bank/card transactions.</summary>
    private const string CategorizePath = "/api/categorize";

    public static bool IsSupported => OperatingSystem.IsMacOS();

    public static bool IsAllowed(HttpRequest request) =>
        ((HttpMethods.IsGet(request.Method) || HttpMethods.IsHead(request.Method))
         && ReadPaths.Any(p => request.Path.StartsWithSegments(p, StringComparison.OrdinalIgnoreCase)))
        || (HttpMethods.IsPost(request.Method) && request.Path.Equals(CategorizePath, StringComparison.OrdinalIgnoreCase));

    public static string? BearerToken(HttpRequest request)
    {
        var header = request.Headers.Authorization.ToString();
        return header.StartsWith("Bearer ", StringComparison.Ordinal) ? header["Bearer ".Length..].Trim() : null;
    }

    public static async Task<bool> ValidateAsync(string token, FinanceDbContext db, CancellationToken ct)
    {
        if (!token.StartsWith(TokenPrefix, StringComparison.Ordinal) || token.Length > 200)
        {
            return false;
        }

        var stored = await db.Settings.AsNoTracking().Where(s => s.Key == HashKey).Select(s => s.Value).SingleOrDefaultAsync(ct);
        if (stored is null)
        {
            return false;
        }

        var expected = Convert.FromHexString(stored);
        return CryptographicOperations.FixedTimeEquals(Hash(token), expected);
    }

    public static async Task<DateTimeOffset?> CreatedAtAsync(FinanceDbContext db, CancellationToken ct)
    {
        var value = await db.Settings.AsNoTracking().Where(s => s.Key == CreatedKey).Select(s => s.Value).SingleOrDefaultAsync(ct);
        return value is not null && DateTimeOffset.TryParse(value, System.Globalization.CultureInfo.InvariantCulture, out var when) ? when : null;
    }

    /// <summary>Issues a new token (replacing any old one) and puts it in the Keychain.</summary>
    [SupportedOSPlatform("macos")]
    public static async Task EnableAsync(FinanceDbContext db, CancellationToken ct)
    {
        var token = TokenPrefix + Base64Url(RandomNumberGenerator.GetBytes(32));
        await Keychain.SetAsync(KeychainService, KeychainAccount, token, ct);
        await StoreAsync(db, token, ct);
    }

    /// <summary>Records the hash of an issued token (the token itself is never stored here).</summary>
    internal static async Task StoreAsync(FinanceDbContext db, string token, CancellationToken ct)
    {
        await Upsert(db, HashKey, Convert.ToHexString(Hash(token)), ct);
        await Upsert(db, CreatedKey, DateTimeOffset.UtcNow.ToString("O", System.Globalization.CultureInfo.InvariantCulture), ct);
        await db.SaveChangesAsync(ct);
    }

    /// <summary>True when the token in the Keychain is the one this app issued (what the MCP server will send).</summary>
    public static async Task<bool> KeychainTokenValidAsync(FinanceDbContext db, CancellationToken ct) =>
        OperatingSystem.IsMacOS()
        && await Keychain.GetAsync(KeychainService, KeychainAccount, ct) is { } token
        && await ValidateAsync(token, db, ct);

    [SupportedOSPlatform("macos")]
    public static async Task DisableAsync(FinanceDbContext db, CancellationToken ct)
    {
        await db.Settings.Where(s => s.Key == HashKey || s.Key == CreatedKey).ExecuteDeleteAsync(ct);
        await Keychain.DeleteAsync(KeychainService, KeychainAccount, ct);
    }

    private static byte[] Hash(string token) => SHA256.HashData(Encoding.UTF8.GetBytes(token));

    private static string Base64Url(byte[] bytes) =>
        Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');

    private static async Task Upsert(FinanceDbContext db, string key, string value, CancellationToken ct)
    {
        var row = await db.Settings.FindAsync([key], ct);
        if (row is null)
        {
            db.Settings.Add(new AppSetting { Key = key, Value = value });
        }
        else
        {
            row.Value = value;
        }
    }
}

/// <summary>
/// Minimal macOS Keychain access through /usr/bin/security. Secrets never go on a command line (where
/// other processes could see them): writes use `security -i`, which reads the command from stdin.
/// (`add-generic-password -w` with no value reads from the controlling terminal instead of stdin when the
/// app was started from Terminal, which silently stored an empty password.)
/// </summary>
[SupportedOSPlatform("macos")]
public static partial class Keychain
{
    private const string Tool = "/usr/bin/security";
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(15);

    public static async Task SetAsync(string service, string account, string secret, CancellationToken ct)
    {
        // Interactive mode splits the command on whitespace, so only plain token characters are allowed.
        foreach (var value in new[] { service, account, secret })
        {
            if (!SafeValue().IsMatch(value))
            {
                throw new ArgumentException("Keychain values may only contain letters, digits, '-' and '_'.");
            }
        }

        var (code, _, error) = await RunAsync(["-i"], $"add-generic-password -U -s {service} -a {account} -l {service} -w {secret}\n", ct);

        // Read it back: never report success unless the Keychain really holds this exact token.
        if (await GetAsync(service, account, ct) != secret)
        {
            throw new InvalidOperationException($"Couldn't save the access token to the Keychain (exit {code}: {error.Trim()}).");
        }
    }

    public static async Task<string?> GetAsync(string service, string account, CancellationToken ct)
    {
        var (code, stdout, _) = await RunAsync(["find-generic-password", "-s", service, "-a", account, "-w"], null, ct);
        var value = stdout.TrimEnd('\n', '\r');
        return code == 0 && value.Length > 0 ? value : null;
    }

    public static async Task DeleteAsync(string service, string account, CancellationToken ct)
    {
        var (code, _, error) = await RunAsync(["delete-generic-password", "-s", service, "-a", account], null, ct);
        if (code is not 0 and not 44) // 44 = item not found
        {
            throw new InvalidOperationException($"Couldn't remove from the Keychain ({error.Trim()}).");
        }
    }

    [System.Text.RegularExpressions.GeneratedRegex("^[A-Za-z0-9_-]{1,200}$")]
    private static partial System.Text.RegularExpressions.Regex SafeValue();

    private static async Task<(int Code, string Stdout, string Stderr)> RunAsync(string[] args, string? stdin, CancellationToken ct)
    {
        var psi = new ProcessStartInfo(Tool)
        {
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
        };
        foreach (var a in args)
        {
            psi.ArgumentList.Add(a);
        }

        using var process = Process.Start(psi) ?? throw new InvalidOperationException("Couldn't start the Keychain tool.");
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(Timeout);
        try
        {
            var stdout = process.StandardOutput.ReadToEndAsync(timeout.Token);
            var stderr = process.StandardError.ReadToEndAsync(timeout.Token);
            if (stdin is not null)
            {
                await process.StandardInput.WriteAsync(stdin.AsMemory(), timeout.Token);
            }

            process.StandardInput.Close();
            await process.WaitForExitAsync(timeout.Token);
            return (process.ExitCode, await stdout, await stderr);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            try { process.Kill(entireProcessTree: true); } catch (InvalidOperationException) { }
            throw new InvalidOperationException("The Keychain didn't respond. If macOS is showing a Keychain prompt, answer it and try again.");
        }
    }
}
