using System.ComponentModel.DataAnnotations;
using FinanceTracker.Api.Chat;
using FinanceTracker.Api.Security;
using FinanceTracker.Core.Domain;
using FinanceTracker.Infrastructure.Data;
using FinanceTracker.Infrastructure.Services;

namespace FinanceTracker.Api.Endpoints;

public sealed record ChatMessageDto
{
    [Required, RegularExpression("^(user|assistant)$")] public string Role { get; init; } = "user";

    [Required, StringLength(8000, MinimumLength = 1)] public string Content { get; init; } = string.Empty;
}

public sealed record ChatRequest
{
    [Required, MinLength(1), MaxLength(40)] public List<ChatMessageDto> Messages { get; init; } = [];
}

/// <summary>The Ask page, answered by Claude Code on the user's Claude subscription.</summary>
public static class ChatEndpoints
{
    public static void MapChatEndpoints(this RouteGroupBuilder api)
    {
        api.MapGet("/chat/status", async (ClaudeCodeChat chat, FinanceDbContext db, CredentialStore credentials, CancellationToken ct) =>
        {
            // An Anthropic API key from the earlier API-billed version is no longer used; don't keep it.
            await credentials.DeleteAsync(CredentialKind.AnthropicApiKey, ct);

            var status = await chat.GetStatusAsync(ct);
            var accessOn = await McpAccess.CreatedAtAsync(db, ct) is not null;
            var tokenWorks = accessOn && await McpAccess.KeychainTokenValidAsync(db, ct);
            return new
            {
                status.ClaudeFound,
                status.ClaudeVersion,
                status.McpServerBuilt,
                McpAccessEnabled = accessOn,
                McpTokenValid = tokenWorks,
                McpAccessSupported = McpAccess.IsSupported,
                Ready = status.ClaudeFound && status.McpServerBuilt && tokenWorks,
            };
        });

        api.MapPost("/chat", async (ChatRequest body, ClaudeCodeChat chat, FinanceDbContext db, SummaryService summary, CancellationToken ct) =>
        {
            if (body.Messages[^1].Role != "user")
            {
                return Results.BadRequest(new { title = "The last message must be a question." });
            }

            if (await McpAccess.CreatedAtAsync(db, ct) is null)
            {
                return Results.Problem("Turn on Claude access first (on this page or in Settings).", statusCode: StatusCodes.Status409Conflict);
            }

            try
            {
                var reply = await chat.AskAsync(body.Messages.Select(m => new ChatTurn(m.Role, m.Content)).ToList(), summary.Today, ct);
                return Results.Ok(reply);
            }
            catch (ChatException ex)
            {
                return Results.Problem(ex.Message, statusCode: StatusCodes.Status502BadGateway);
            }
        }).RequireRateLimiting("chat");
    }
}
