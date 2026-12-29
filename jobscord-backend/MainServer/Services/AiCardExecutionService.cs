using System.Net;
using System.Text.Json;
using MainServer.Models;
using MainServer.Options;
using MainServer.Repositories;
using Microsoft.Extensions.Options;

namespace MainServer.Services;

public sealed class AiCardExecutionService(IAiCardRepository cards, IMcpClientService mcp,
    IUserRepository users, IOptions<McpServerOptions> options, IGoogleVaultService? googleVault = null) : IAiCardExecutionService
{
    private static string? Tool(ApprovalCard card)
    {
        string? Field(string key) => card.proposal.TryGetProperty(key, out var value) &&
            value.ValueKind is JsonValueKind.String or JsonValueKind.Number ? value.ToString() : null;
        bool HasTrue(string key) => card.proposal.TryGetProperty(key, out var value) && value.ValueKind == JsonValueKind.True;

        return card.action_type switch
        {
            "create_event" => "calendar.create",
            "update_event" => Field("operation") is "delete" or "cancel" || HasTrue("cancel") ? "calendar.delete" : "calendar.update",
            "summary" or "minutes" or "resource" when Field("target") == "google_docs" || Field("destination") == "google_docs" => "docs.create",
            "github_issue" => "issues.create",
            "todo" when Field("target") == "github" || !string.IsNullOrWhiteSpace(Field("repository_id")) => "issues.create",
            _ => null
        };
    }

    public async Task<ExecutionOutcome> ExecuteAsync(ApprovalCard card, Guid userId, CancellationToken ct)
    {
        async Task<ExecutionOutcome> Record(string status, string? resultId, string? error)
        {
            // Persist the outcome even if the caller disconnected during dispatch.
            var saved = await cards.RecordExecutionResultAsync(card.workspace_id, card.card_id, card.IdempotencyKey,
                status, resultId, error, CancellationToken.None) ?? throw new InvalidOperationException("CARD_STATE_CONFLICT");
            return new(saved, status, resultId, error, false);
        }

        var tool = Tool(card);
        if (tool is null) return await Record("executed", null, null);

        var job = await cards.GetSyncJobAsync(card.workspace_id, card.IdempotencyKey, ct);
        if (job?.Status is not ("executed" or "unknown_result"))
            job = await cards.UpsertSyncJobAsync(card.workspace_id, card.card_id, tool, card.IdempotencyKey, ct);
        if (job.Status == "executed")
            return new(card with { status = "executed" }, job.Status, job.ResultId, null, false);
        if (job.Status == "unknown_result")
            return new(card, job.Status, null, "UNKNOWN_RESULT", true);

        var request = new McpExecuteRequest
        {
            CardId = card.card_id.ToString(), ExpectedVersion = card.version, IdempotencyKey = card.IdempotencyKey,
            ToolName = tool, OAuthScopeRef = userId.ToString(),
            Arguments = card.proposal.Deserialize<Dictionary<string, object?>>()!
        };
        // 실행 계정(승인한 사람)의 토큰만 넘긴다. 캘린더·문서는 WBS 4.3 Google 금고에서 받는다.
        var token = options.Value.ExecutionMode != "live" ? null
            : tool == "issues.create" ? await users.GetGitHubAccessTokenAsync(userId, ct)
            : googleVault is null ? null : await googleVault.GetAccessTokenAsync(userId, ct);
        McpExecuteResponse response;
        try
        {
            response = await mcp.ExecuteAsync(request, token, ct);
        }
        catch (HttpRequestException ex) when (ex.StatusCode == HttpStatusCode.BadRequest)
        {
            return await Record("failed", null, ex.Message == "SCOPE_REQUIRED" ? "SCOPE_REQUIRED" : "INVALID_ARGUMENTS");
        }
        catch (HttpRequestException ex) when (ex.StatusCode == HttpStatusCode.Conflict)
        {
            return await Record("failed", null, "KEY_CONFLICT");
        }
        catch (Exception ex) when (ex is HttpRequestException or OperationCanceledException or TimeoutException or IOException or JsonException)
        {
            return await Record("unknown_result", null, "UNKNOWN_RESULT");
        }
        return await Record("executed", response.ResultId, null);
    }
}
