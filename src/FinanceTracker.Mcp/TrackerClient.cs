using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Text.Json;

namespace FinanceTracker.Mcp;

/// <summary>
/// Talks to the locally running FinanceTracker API with the read-only token from the macOS Keychain.
/// The token is never written to disk or config by this process.
/// </summary>
public sealed class TrackerClient : IDisposable
{
    private const string KeychainService = "FinanceTracker-MCP";
    private static readonly string KeychainAccount =
        Environment.GetEnvironmentVariable("FINANCETRACKER_KEYCHAIN_ACCOUNT") is { Length: > 0 } a ? a : "default";

    private readonly HttpClient _http;
    private readonly SemaphoreSlim _tokenLock = new(1, 1);
    private string? _token;

    public TrackerClient()
    {
        var port = int.TryParse(Environment.GetEnvironmentVariable("FINANCETRACKER_PORT"), out var p) ? p : 5443;
        var handler = new SocketsHttpHandler
        {
            AllowAutoRedirect = false,
            UseCookies = false,
            // The API listens on 127.0.0.1 only; connect there directly while keeping "localhost" for
            // the TLS name check against the (trusted) ASP.NET Core development certificate.
            ConnectCallback = async (_, ct) =>
            {
                var socket = new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp) { NoDelay = true };
                try
                {
                    await socket.ConnectAsync(new IPEndPoint(IPAddress.Loopback, port), ct);
                    return new NetworkStream(socket, ownsSocket: true);
                }
                catch
                {
                    socket.Dispose();
                    throw;
                }
            },
        };
        _http = new HttpClient(handler) { BaseAddress = new Uri($"https://localhost:{port}/"), Timeout = TimeSpan.FromSeconds(30) };
    }

    public Task<JsonElement> GetAsync(string pathAndQuery, CancellationToken ct) => SendAsync(HttpMethod.Get, pathAndQuery, null, ct);

    public Task<JsonElement> PostAsync(string path, object body, CancellationToken ct) => SendAsync(HttpMethod.Post, path, body, ct);

    private async Task<JsonElement> SendAsync(HttpMethod method, string pathAndQuery, object? body, CancellationToken ct)
    {
        for (var attempt = 0; ; attempt++)
        {
            var token = await GetTokenAsync(refresh: attempt > 0, ct);
            using var request = new HttpRequestMessage(method, pathAndQuery);
            request.Headers.Authorization = new("Bearer", token);
            if (body is not null)
            {
                request.Content = System.Net.Http.Json.JsonContent.Create(body, options: new JsonSerializerOptions(JsonSerializerDefaults.Web));
            }

            HttpResponseMessage response;
            try
            {
                response = await _http.SendAsync(request, ct);
            }
            catch (HttpRequestException ex) when (ex.InnerException is SocketException)
            {
                throw new TrackerException("FinanceTracker isn't running. Ask the user to start it (`make run`) and unlock it.");
            }
            catch (HttpRequestException ex) when (ex.InnerException is System.Security.Authentication.AuthenticationException)
            {
                throw new TrackerException("Couldn't verify FinanceTracker's HTTPS certificate. Run `dotnet dev-certs https --trust`.");
            }

            using (response)
            {
                if (response.StatusCode == HttpStatusCode.Unauthorized && attempt == 0)
                {
                    continue; // token may have been rotated: re-read it from the Keychain once
                }

                var text = await response.Content.ReadAsStringAsync(ct);
                if (!response.IsSuccessStatusCode)
                {
                    throw new TrackerException(response.StatusCode switch
                    {
                        HttpStatusCode.Locked => "FinanceTracker is locked. Ask the user to unlock it in their browser, then try again.",
                        HttpStatusCode.Unauthorized => "Claude access was turned off or replaced. Re-enable it in FinanceTracker → Settings → Claude access.",
                        HttpStatusCode.NotFound => "Not found.",
                        HttpStatusCode.BadRequest => $"FinanceTracker rejected the request: {Truncate(text, 500)}",
                        _ => $"FinanceTracker returned {(int)response.StatusCode}: {Truncate(text, 300)}",
                    });
                }

                using var doc = JsonDocument.Parse(text);
                return doc.RootElement.Clone();
            }
        }
    }

    private async Task<string> GetTokenAsync(bool refresh, CancellationToken ct)
    {
        await _tokenLock.WaitAsync(ct);
        try
        {
            if (_token is null || refresh)
            {
                _token = await ReadKeychainAsync(ct)
                    ?? throw new TrackerException("Claude access isn't turned on. Enable it in FinanceTracker → Settings → Claude access.");
            }

            return _token;
        }
        finally
        {
            _tokenLock.Release();
        }
    }

    private static async Task<string?> ReadKeychainAsync(CancellationToken ct)
    {
        if (!OperatingSystem.IsMacOS())
        {
            return null;
        }

        var psi = new ProcessStartInfo("/usr/bin/security")
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
        };
        foreach (var a in new[] { "find-generic-password", "-s", KeychainService, "-a", KeychainAccount, "-w" })
        {
            psi.ArgumentList.Add(a);
        }

        using var process = Process.Start(psi);
        if (process is null)
        {
            return null;
        }

        var output = await process.StandardOutput.ReadToEndAsync(ct);
        await process.StandardError.ReadToEndAsync(ct);
        await process.WaitForExitAsync(ct);
        var token = output.Trim();
        return process.ExitCode == 0 && token.Length > 0 ? token : null;
    }

    private static string Truncate(string s, int max) => s.Length <= max ? s : s[..max] + "…";

    public void Dispose()
    {
        _http.Dispose();
        _tokenLock.Dispose();
    }
}

public sealed class TrackerException(string message) : Exception(message);
