using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using FinanceTracker.Api.Chat;

namespace FinanceTracker.Api.Tests;

public sealed class ClaudeCodeChatTests
{
    [Fact]
    public void Stream_output_gives_answer_and_tools_used()
    {
        const string stdout = """
            {"type":"system","subtype":"init","tools":["mcp__financetracker__list_loans"]}
            {"type":"assistant","message":{"content":[{"type":"tool_use","id":"t1","name":"mcp__financetracker__list_loans","input":{}}]}}
            {"type":"user","message":{"content":[{"type":"tool_result","tool_use_id":"t1","content":"[]"}]}}
            {"type":"assistant","message":{"content":[{"type":"tool_use","id":"t2","name":"mcp__financetracker__get_spending","input":{}},{"type":"text","text":"..."}]}}
            {"type":"result","subtype":"success","is_error":false,"result":"You owe **$15,000** on your car."}
            """;
        var parsed = ClaudeCodeChat.ParseStream(stdout);
        Assert.False(parsed.IsError);
        Assert.Equal("You owe **$15,000** on your car.", parsed.Result);
        Assert.Equal(["list_loans", "get_spending"], parsed.ToolsUsed);
    }

    [Fact]
    public void Error_result_is_flagged()
    {
        var parsed = ClaudeCodeChat.ParseStream("""{"type":"result","subtype":"success","is_error":true,"result":"Not logged in · Please run /login"}""");
        Assert.True(parsed.IsError);
        Assert.Contains("signed in", ClaudeCodeChat.Friendly(parsed.Result), StringComparison.Ordinal);
    }

    [Fact]
    public void Max_turns_without_result_text_is_flagged()
    {
        var parsed = ClaudeCodeChat.ParseStream("""{"type":"result","subtype":"error_max_turns","is_error":false}""");
        Assert.True(parsed.IsError);
        Assert.Contains("too many lookups", ClaudeCodeChat.Friendly(parsed.Result), StringComparison.Ordinal);
    }

    [Fact]
    public void Prompt_includes_earlier_turns_as_context()
    {
        Assert.Equal("What's my net worth?", ClaudeCodeChat.BuildPrompt([new("user", " What's my net worth? ")]));

        var prompt = ClaudeCodeChat.BuildPrompt([new("user", "Spending in May?"), new("assistant", "$1,200."), new("user", "And June?")]);
        Assert.StartsWith("Conversation so far", prompt, StringComparison.Ordinal);
        Assert.Contains("User: Spending in May?", prompt, StringComparison.Ordinal);
        Assert.Contains("Assistant: $1,200.", prompt, StringComparison.Ordinal);
        Assert.EndsWith("New question: And June?", prompt, StringComparison.Ordinal);
    }
}

public sealed class ChatEndpointTests : IClassFixture<ApiFactory>
{
    private const string Password = "integration test password";
    private readonly ApiFactory _factory;

    public ChatEndpointTests(ApiFactory factory) => _factory = factory;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private async Task<HttpClient> SessionAsync()
    {
        var session = _factory.Session ??= _factory.CreateApiClient();
        var status = await session.GetFromJsonAsync<JsonElement>("/api/vault/status", Ct);
        var state = status.GetProperty("state").GetString();
        if (state != "Unlocked")
        {
            var path = state == "NotInitialized" ? "/api/vault/setup" : "/api/vault/unlock";
            Assert.Equal(HttpStatusCode.NoContent, (await session.PostAsJsonAsync(path, new { password = Password }, Ct)).StatusCode);
        }

        return session;
    }

    [Fact]
    public async Task Status_reports_setup_steps()
    {
        var session = await SessionAsync();
        var status = await session.GetFromJsonAsync<JsonElement>("/api/chat/status", Ct);
        Assert.False(status.GetProperty("mcpAccessEnabled").GetBoolean());
        Assert.False(status.GetProperty("ready").GetBoolean());
    }

    [Fact]
    public async Task Asking_requires_claude_access_and_a_question()
    {
        var session = await SessionAsync();
        var noAccess = await session.PostAsJsonAsync("/api/chat", new { messages = new[] { new { role = "user", content = "Net worth?" } } }, Ct);
        Assert.Equal(HttpStatusCode.Conflict, noAccess.StatusCode);

        var badRole = await session.PostAsJsonAsync("/api/chat", new { messages = new[] { new { role = "system", content = "x" } } }, Ct);
        Assert.Equal(HttpStatusCode.BadRequest, badRole.StatusCode);
    }
}
