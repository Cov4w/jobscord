using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Dapper;
using Microsoft.AspNetCore.Mvc;
using Npgsql;

namespace MainServer.Controllers;

public record InternalCardCandidate(
    string source_type,
    JsonElement source_ids,
    string action_type,
    string? assignee_id,
    JsonElement proposal,
    string? rationale,
    JsonElement evidence_quotes,
    string idempotency_key);

public record InternalCardBatch(Guid workspace_id, IReadOnlyList<InternalCardCandidate> cards);

[ApiController]
[Route("internal/ai-cards")]
public sealed class InternalAiCardsController(
    NpgsqlDataSource source,
    IConfiguration config,
    IHttpClientFactory httpFactory,
    ILogger<InternalAiCardsController> logger) : ControllerBase
{
    private static readonly HashSet<string> AllowedActions =
        ["create_event", "update_event", "todo", "decision", "summary"];

    [HttpPost]
    public async Task<IActionResult> Ingest(InternalCardBatch batch, CancellationToken ct)
    {
        var expected = config["AmbientServer:InternalSecret"] ?? config["AMBIENT_INTERNAL_SECRET"];
        var supplied = Request.Headers["X-Internal-Secret"].ToString();
        if (string.IsNullOrWhiteSpace(expected) || string.IsNullOrEmpty(supplied)
            || !CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(expected), Encoding.UTF8.GetBytes(supplied)))
            return Unauthorized();

        if (batch.workspace_id == Guid.Empty || batch.cards is null || batch.cards.Count == 0 || batch.cards.Count > 20)
            return BadRequest();

        await using var conn = await source.OpenConnectionAsync(ct);
        var created = new List<(Guid CardId, string ActionType, string? Title)>();
        const string sql = """
            INSERT INTO approval_cards (
                workspace_id, source_type, source_ids, action_type, status,
                assignee_id, rationale, evidence_quotes, form_json, idempotency_key)
            VALUES (
                @workspaceId, @sourceType, @sourceIds::jsonb, @actionType, 'pending',
                @assigneeId, @rationale, @evidenceQuotes::jsonb, @formJson::jsonb, @idempotencyKey)
            ON CONFLICT (idempotency_key) DO NOTHING
            RETURNING id
            """;

        foreach (var card in batch.cards)
        {
            if (card.source_type is not ("chat" or "voice")
                || !AllowedActions.Contains(card.action_type)
                || string.IsNullOrWhiteSpace(card.idempotency_key)
                || card.source_ids.ValueKind != JsonValueKind.Array
                || card.evidence_quotes.ValueKind != JsonValueKind.Array)
                continue;

            var formJson = card.proposal.ValueKind == JsonValueKind.Object ? card.proposal.GetRawText() : "{}";
            var cardId = await conn.ExecuteScalarAsync<Guid?>(new CommandDefinition(sql, new
            {
                workspaceId = batch.workspace_id,
                sourceType = card.source_type,
                sourceIds = card.source_ids.GetRawText(),
                actionType = card.action_type,
                assigneeId = string.IsNullOrWhiteSpace(card.assignee_id) ? "UNASSIGNED" : card.assignee_id,
                rationale = card.rationale,
                evidenceQuotes = card.evidence_quotes.GetRawText(),
                formJson,
                idempotencyKey = card.idempotency_key
            }, cancellationToken: ct));

            if (cardId is { } id)
            {
                string? title = null;
                if (card.proposal.ValueKind == JsonValueKind.Object)
                {
                    if (card.proposal.TryGetProperty("title", out var t) && t.ValueKind == JsonValueKind.String) title = t.GetString();
                    else if (card.proposal.TryGetProperty("content", out var c) && c.ValueKind == JsonValueKind.String) title = c.GetString();
                }
                created.Add((id, card.action_type, title));
            }
        }

        var rtcInternalUrl = config["RtcServer:InternalUrl"];
        if (created.Count > 0 && !string.IsNullOrWhiteSpace(rtcInternalUrl))
        {
            _ = NotifyRtcAsync(rtcInternalUrl.TrimEnd('/'), expected, batch.workspace_id, created);
        }

        return StatusCode(StatusCodes.Status201Created, new { inserted = created.Count });
    }

    private async Task NotifyRtcAsync(string rtcBaseUrl, string secret, Guid workspaceId,
        List<(Guid CardId, string ActionType, string? Title)> created)
    {
        try
        {
            var client = httpFactory.CreateClient();
            client.Timeout = TimeSpan.FromSeconds(3);
            foreach (var (cardId, actionType, title) in created)
            {
                var body = JsonSerializer.Serialize(new { workspace_id = workspaceId, card_id = cardId, action_type = actionType, title });
                using var req = new HttpRequestMessage(HttpMethod.Post, $"{rtcBaseUrl}/internal/events/ai-cards")
                {
                    Content = new StringContent(body, Encoding.UTF8, "application/json")
                };
                req.Headers.Add("X-Internal-Secret", secret);
                using var resp = await client.SendAsync(req);
                if (!resp.IsSuccessStatusCode)
                    logger.LogWarning("RtcServer AI card push returned {StatusCode} for card {CardId}", resp.StatusCode, cardId);
            }
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "RtcServer AI card push failed for workspace {WorkspaceId}", workspaceId);
        }
    }
}
