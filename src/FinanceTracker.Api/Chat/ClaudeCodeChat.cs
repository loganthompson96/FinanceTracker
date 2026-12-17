using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using FinanceTracker.Api.Security;

namespace FinanceTracker.Api.Chat;

public sealed record ChatTurn(string Role, string Content);

public sealed record ChatReply(string Answer, IReadOnlyList<string> ToolsUsed);

public sealed class ChatException(string message) : Exception(message);

public sealed class ChatOptions
{
    /// <summary>Path to the `claude` CLI; found automatically when empty.</summary>
    public string? ClaudePath { get; set; }

    /// <summary>Path to the built MCP server (financetracker-mcp.dll); defaults to artifacts/mcp in the repo.</summary>
    public string? McpServerPath { get; set; }

    public int TimeoutSeconds { get; set; } = 180;
}

/// <summary>
/// "Ask" page: answers questions by running Claude Code headless (`claude -p`) with the user's own
/// Claude subscription. Claude Code gets no built-in tools (no files, no shell), none of the user's other
/// settings or MCP servers, and only the read-only FinanceTracker MCP server. Sessions aren't saved to disk.
/// </summary>
public sealed class ClaudeCodeChat(Microsoft.Extensions.Options.IOptions<ChatOptions> options, IWebHostEnvironment env, IConfiguration config, ILogger<ClaudeCodeChat> logger)
{
    private const string ServerName = "financetracker";
    private const string ToolPrefix = "mcp__" + ServerName + "__";
    private static readonly SemaphoreSlim OneAtATime = new(1, 1);

    // Credentials that would switch Claude Code from the subscription to pay-per-use API billing,
    // and markers of a parent Claude Code session.
    private static readonly string[] ScrubbedEnv = ["ANTHROPIC_API_KEY", "ANTHROPIC_AUTH_TOKEN", "ANTHROPIC_BASE_URL", "CLAUDECODE", "CLAUDE_CODE_ENTRYPOINT"];

    public sealed record Status(bool ClaudeFound, string? ClaudeVersion, bool McpServerBuilt);

    public string? ClaudePath => FindClaude();

    public string McpServerPath => options.Value.McpServerPath is { Length: > 0 } p
        ? p
        : Path.GetFullPath(Path.Combine(env.ContentRootPath, "..", "..", "artifacts", "mcp", "financetracker-mcp.dll"));

    /// <summary>The command that registers the built MCP server with Claude Code, with this machine's real paths.</summary>
    public string McpAddCommand => $"claude mcp add {ServerName} --scope user -- {Quote(DotnetHost())} {Quote(McpServerPath)}";

    private static string Quote(string path) => path.Contains(' ', StringComparison.Ordinal) ? $"\"{path}\"" : path;

    public async Task<Status> GetStatusAsync(CancellationToken ct)
    {
        var claude = FindClaude();
        string? version = null;
        if (claude is not null)
        {
            var (code, stdout, _) = await RunAsync(claude, ["--version"], null, null, TimeSpan.FromSeconds(15), ct);
            version = code == 0 ? stdout.Trim() : null;
        }

        return new Status(version is not null, version, File.Exists(McpServerPath));
    }

    public async Task<ChatReply> AskAsync(IReadOnlyList<ChatTurn> history, DateOnly today, CancellationToken ct)
    {
        var claude = FindClaude() ?? throw new ChatException("Claude Code isn't installed (couldn't find the `claude` command).");
        if (!File.Exists(McpServerPath))
        {
            throw new ChatException("The FinanceTracker MCP server isn't built yet. Run `make mcp` in the repo, then try again.");
        }

        if (!await OneAtATime.WaitAsync(TimeSpan.FromSeconds(1), ct))
        {
            throw new ChatException("Still working on the previous question.");
        }

        var workDir = Directory.CreateTempSubdirectory("ft-ask-");
        try
        {
            var args = new List<string>
            {
                "-p",
                "--output-format", "stream-json",
                "--verbose",
                "--no-session-persistence",
                "--setting-sources", "",
                "--strict-mcp-config",
                "--mcp-config", McpConfigJson(),
                "--tools", "",
                "--allowedTools", ToolPrefix + "*",
                "--disallowedTools", ToolPrefix + "categorize_transactions", // the Ask page only reads
                "--permission-mode", "dontAsk",
                "--disable-slash-commands",
                "--system-prompt", SystemPrompt(today),
            };

            var timeout = TimeSpan.FromSeconds(Math.Clamp(options.Value.TimeoutSeconds, 30, 600));
            var (code, stdout, stderr) = await RunAsync(claude, args, BuildPrompt(history), workDir.FullName, timeout, ct);
            var parsed = ParseStream(stdout);

            if (parsed.Result is { } result && !parsed.IsError && result.Trim().Length > 0)
            {
                return new ChatReply(result.Trim(), parsed.ToolsUsed);
            }

            var message = parsed.Result ?? FirstLine(stderr);
            logger.LogWarning("Claude Code exited {Code}: {Message}", code, Truncate(message, 300));
            throw new ChatException(Friendly(message));
        }
        catch (TimeoutException)
        {
            throw new ChatException("Claude took too long to answer. Try a more specific question.");
        }
        finally
        {
            OneAtATime.Release();
            try { workDir.Delete(recursive: true); } catch (IOException) { }
        }
    }

    /// <summary>Earlier turns go in as a transcript; Claude Code runs each question as a fresh, unsaved session.</summary>
    internal static string BuildPrompt(IReadOnlyList<ChatTurn> history)
    {
        var question = history[^1].Content.Trim();
        var earlier = history.Take(history.Count - 1).TakeLast(20).ToList();
        if (earlier.Count == 0)
        {
            return question;
        }

        var sb = new StringBuilder("Conversation so far (for context):\n\n");
        foreach (var turn in earlier)
        {
            sb.Append(turn.Role == "assistant" ? "Assistant: " : "User: ").Append(Truncate(turn.Content.Trim(), 4000)).Append("\n\n");
        }

        return sb.Append("New question: ").Append(question).ToString();
    }

    internal sealed record StreamResult(string? Result, bool IsError, IReadOnlyList<string> ToolsUsed);

    /// <summary>Reads `--output-format stream-json` output: tool calls from assistant messages, the answer from the result line.</summary>
    internal static StreamResult ParseStream(string stdout)
    {
        string? result = null;
        var isError = false;
        var tools = new List<string>();
        foreach (var line in stdout.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            if (!line.StartsWith('{'))
            {
                continue;
            }

            try
            {
                using var doc = JsonDocument.Parse(line);
                var root = doc.RootElement;
                var type = root.TryGetProperty("type", out var t) ? t.GetString() : null;
                if (type == "assistant" && root.TryGetProperty("message", out var msg) && msg.TryGetProperty("content", out var content)
                    && content.ValueKind == JsonValueKind.Array)
                {
                    foreach (var block in content.EnumerateArray())
                    {
                        if (block.TryGetProperty("type", out var bt) && bt.GetString() == "tool_use"
                            && block.TryGetProperty("name", out var name) && name.GetString() is { } n)
                        {
                            tools.Add(n.StartsWith(ToolPrefix, StringComparison.Ordinal) ? n[ToolPrefix.Length..] : n);
                        }
                    }
                }
                else if (type == "result")
                {
                    result = root.TryGetProperty("result", out var r) && r.ValueKind == JsonValueKind.String ? r.GetString() : null;
                    isError = (root.TryGetProperty("is_error", out var e) && e.ValueKind == JsonValueKind.True)
                              || (root.TryGetProperty("subtype", out var st) && st.GetString() is { } s && s != "success");
                    if (result is null && root.TryGetProperty("subtype", out var sub))
                    {
                        result = sub.GetString();
                    }
                }
            }
            catch (JsonException)
            {
                // Not a JSON event line; ignore.
            }
        }

        return new StreamResult(result, isError, tools);
    }

    internal static string Friendly(string? message)
    {
        var m = message ?? string.Empty;
        if (m.Contains("login", StringComparison.OrdinalIgnoreCase) || m.Contains("log in", StringComparison.OrdinalIgnoreCase)
            || m.Contains("authenticat", StringComparison.OrdinalIgnoreCase) || m.Contains("API key", StringComparison.OrdinalIgnoreCase))
        {
            return "Claude Code isn't signed in. Run `claude` in Terminal and sign in with your Claude account, then try again.";
        }

        if (m.Contains("limit", StringComparison.OrdinalIgnoreCase))
        {
            return "You've hit your Claude usage limit for now. " + Truncate(m, 200);
        }

        if (m.Contains("error_max_turns", StringComparison.Ordinal))
        {
            return "That question needed too many lookups. Try asking something more specific.";
        }

        return m.Length > 0 ? "Claude Code couldn't answer: " + Truncate(m, 300) : "Claude Code didn't return an answer. Try again.";
    }

    private string McpConfigJson()
    {
        var port = Uri.TryCreate(config["Kestrel:Endpoints:Https:Url"], UriKind.Absolute, out var url) ? url.Port : 5443;
        var server = new Dictionary<string, object>
        {
            ["command"] = DotnetHost(),
            ["args"] = new[] { McpServerPath },
            ["env"] = new Dictionary<string, string>
            {
                ["FINANCETRACKER_PORT"] = port.ToString(CultureInfo.InvariantCulture),
                ["FINANCETRACKER_KEYCHAIN_ACCOUNT"] = McpAccess.KeychainAccount,
            },
        };
        return JsonSerializer.Serialize(new { mcpServers = new Dictionary<string, object> { [ServerName] = server } });
    }

    private static string SystemPrompt(DateOnly today) => $"""
        You answer questions about the user's personal finances for FinanceTracker, their private, local finance app.
        Today is {today.ToString("dddd, MMMM d, yyyy", CultureInfo.InvariantCulture)}.

        Use the financetracker tools to look up real figures before answering; never guess numbers. They are read-only.
        Data notes:
        - Amounts are USD. In transactions, negative = money out, positive = money in.
        - Credit card and loan balances are debts. Loan balances are estimated from the terms the user entered.
        - Crypto and stock values are market values as of the last sync. Vested stock is a value the user typed in.
        - Spending totals cover bank and credit card accounts and exclude transfers and card payments.

        Answer in a few sentences or a short list or table (Markdown). Lead with the number the user asked for, state the date
        range you used, and mention when data may be incomplete (for example, an account that hasn't synced recently).
        You can explain, compare and do arithmetic, but don't give personalized investment, tax or legal advice beyond
        general information. If a tool says FinanceTracker is locked or access is off, tell the user exactly that.
        """;

    private string? FindClaude()
    {
        if (options.Value.ClaudePath is { Length: > 0 } configured)
        {
            return File.Exists(configured) ? configured : null;
        }

        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        var candidates = (Environment.GetEnvironmentVariable("PATH") ?? string.Empty)
            .Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries)
            .Select(dir => Path.Combine(dir, "claude"))
            .Concat([
                Path.Combine(home, ".local", "bin", "claude"),
                Path.Combine(home, ".claude", "local", "claude"),
                "/opt/homebrew/bin/claude",
                "/usr/local/bin/claude",
            ]);
        return candidates.FirstOrDefault(File.Exists);
    }

    /// <summary>The dotnet host this app runs on (…/shared/Microsoft.NETCore.App/x.y.z/ → …/dotnet).</summary>
    private static string DotnetHost()
    {
        var runtimeDir = RuntimeEnvironment.GetRuntimeDirectory();
        var root = Path.GetFullPath(Path.Combine(runtimeDir, "..", "..", ".."));
        var host = Path.Combine(root, OperatingSystem.IsWindows() ? "dotnet.exe" : "dotnet");
        return File.Exists(host) ? host : "dotnet";
    }

    private static async Task<(int Code, string Stdout, string Stderr)> RunAsync(
        string file, IEnumerable<string> args, string? stdin, string? workDir, TimeSpan timeout, CancellationToken ct)
    {
        var psi = new ProcessStartInfo(file)
        {
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            WorkingDirectory = workDir ?? Environment.CurrentDirectory,
            StandardOutputEncoding = Encoding.UTF8,
        };
        foreach (var a in args)
        {
            psi.ArgumentList.Add(a);
        }

        foreach (var name in ScrubbedEnv)
        {
            psi.Environment.Remove(name);
        }

        using var process = Process.Start(psi) ?? throw new ChatException("Couldn't start Claude Code.");
        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeoutCts.CancelAfter(timeout);
        try
        {
            var stdout = process.StandardOutput.ReadToEndAsync(timeoutCts.Token);
            var stderr = process.StandardError.ReadToEndAsync(timeoutCts.Token);
            if (stdin is not null)
            {
                await process.StandardInput.WriteAsync(stdin.AsMemory(), timeoutCts.Token);
            }

            process.StandardInput.Close();
            await process.WaitForExitAsync(timeoutCts.Token);
            return (process.ExitCode, await stdout, await stderr);
        }
        catch (OperationCanceledException)
        {
            try { process.Kill(entireProcessTree: true); } catch (InvalidOperationException) { }
            if (ct.IsCancellationRequested)
            {
                throw;
            }

            throw new TimeoutException();
        }
    }

    private static string FirstLine(string s) => s.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).FirstOrDefault() ?? string.Empty;

    private static string Truncate(string s, int max) => s.Length <= max ? s : s[..max] + "…";
}
