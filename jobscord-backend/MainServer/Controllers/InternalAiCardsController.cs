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
    string idempotency_key,
    Guid? merge_card_id = null,
    int? expected_version = null,
    string? proposer_id = null,
    Guid? meeting_id = null);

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

    private bool IsAuthorized(out string secret)
    {
        secret = config["AmbientServer:InternalSecret"] ?? config["AMBIENT_INTERNAL_SECRET"] ?? string.Empty;
        var supplied = Request.Headers["X-Internal-Secret"].ToString();
        return !string.IsNullOrWhiteSpace(secret) && !string.IsNullOrEmpty(supplied)
            && CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(secret), Encoding.UTF8.GetBytes(supplied));
    }

    [HttpGet("pending")]
    public async Task<IActionResult> Pending([FromQuery] Guid workspace_id, CancellationToken ct,
                                              [FromQuery] string? source_type = null)
    {
        if (!IsAuthorized(out _)) return Unauthorized();
        if (workspace_id == Guid.Empty) return BadRequest();

        await using var conn = await source.OpenConnectionAsync(ct);
        const string sql = """
            SELECT jsonb_build_object(
                'card_id', id,
                'version', version,
                'action_type', action_type,
                'proposal', form_json,
                'evidence_quotes', evidence_quotes,
                'created_at', created_at)::text
            FROM approval_cards
            WHERE workspace_id = @workspaceId
              AND status = 'pending'
              AND (@sourceType::text IS NULL OR source_type = @sourceType)
              AND created_at >= now() - interval '10 minutes'
            ORDER BY created_at DESC
            LIMIT 10
            """;
        var rows = await conn.QueryAsync<string>(new CommandDefinition(sql, new
        {
            workspaceId = workspace_id,
            sourceType = source_type is "chat" or "voice" ? source_type : null
        }, cancellationToken: ct));
        var parsed = rows.Select(r => JsonSerializer.Deserialize<JsonElement>(r)).ToList();
        return Ok(parsed);
    }

    [HttpPost]
    public async Task<IActionResult> Ingest(InternalCardBatch batch, CancellationToken ct)
    {
        if (!IsAuthorized(out var expected)) return Unauthorized();

        if (batch.workspace_id == Guid.Empty || batch.cards is null || batch.cards.Count == 0 || batch.cards.Count > 20)
            return BadRequest();

        await using var conn = await source.OpenConnectionAsync(ct);
        var created = new List<(Guid CardId, string ActionType, string? Title)>();
        var insertedCount = 0;
        var mergedCount = 0;

        const string insertSql = """
            WITH active_members AS NOT MATERIALIZED (
                SELECT wm.user_id, wm.role
                FROM workspace_members wm
                JOIN users u ON u.id = wm.user_id
                WHERE wm.workspace_id = @workspaceId AND u.deleted_at IS NULL
            )
            INSERT INTO approval_cards (
                workspace_id, source_type, source_ids, action_type, status,
                assignee_id, rationale, evidence_quotes, form_json, idempotency_key, proposer_id)
            VALUES (
                @workspaceId, @sourceType, @sourceIds::jsonb, @actionType, 'pending',
                @assigneeId, @rationale, @evidenceQuotes::jsonb, @formJson::jsonb, @idempotencyKey,
                COALESCE(
                    (SELECT user_id FROM active_members WHERE user_id = @proposerId),
                    (SELECT m.started_by FROM meetings m
                     JOIN active_members a ON a.user_id = m.started_by
                     WHERE m.workspace_id = @workspaceId AND @sourceType = 'voice'
                       AND m.id = COALESCE(@meetingId,
                           (SELECT meeting_id FROM meeting_utterances WHERE id = @utteranceId))),
                    (SELECT user_id FROM active_members WHERE role = 'PM')))
            ON CONFLICT (idempotency_key) DO NOTHING
            RETURNING id
            """;

        // 사용자가 수동 편집(version 증가)했거나 이미 승인/반려한 카드는 덮어쓰지 않음
        const string mergeSql = """
            UPDATE approval_cards
            SET form_json = form_json || @formJson::jsonb,
                (source_ids, evidence_quotes) = (
                    SELECT COALESCE(jsonb_agg(src ORDER BY batch, pos), '[]'::jsonb),
                           COALESCE(jsonb_agg(quote ORDER BY batch, pos), '[]'::jsonb)
                    FROM (
                        SELECT DISTINCT ON (p.src, p.quote) p.src, p.quote, b.batch, p.pos
                        FROM (VALUES (1, approval_cards.source_ids, approval_cards.evidence_quotes),
                                     (2, @sourceIds::jsonb, @evidenceQuotes::jsonb)) AS b(batch, s_arr, q_arr)
                        CROSS JOIN LATERAL ROWS FROM (
                            jsonb_array_elements(b.s_arr),
                            jsonb_array_elements(b.q_arr)
                        ) WITH ORDINALITY AS p(src, quote, pos)
                        WHERE p.src IS NOT NULL AND p.quote IS NOT NULL
                        ORDER BY p.src, p.quote, b.batch, p.pos
                    ) AS dedup
                ),
                rationale = COALESCE(@rationale, rationale),
                version = version + 1,
                updated_at = now()
            WHERE id = @mergeCardId
              AND workspace_id = @workspaceId
              AND status = 'pending'
              AND source_type = @sourceType
              AND version = @expectedVersion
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
            string? title = null;
            if (card.proposal.ValueKind == JsonValueKind.Object)
            {
                if (card.proposal.TryGetProperty("title", out var t) && t.ValueKind == JsonValueKind.String) title = t.GetString();
                else if (card.proposal.TryGetProperty("content", out var c) && c.ValueKind == JsonValueKind.String) title = c.GetString();
            }

            if (card.merge_card_id is { } mergeId && card.expected_version is { } expectedVer and > 0)
            {
                var updatedId = await conn.ExecuteScalarAsync<Guid?>(new CommandDefinition(mergeSql, new
                {
                    mergeCardId = mergeId,
                    workspaceId = batch.workspace_id,
                    sourceType = card.source_type,
                    expectedVersion = expectedVer,
                    formJson,
                    sourceIds = card.source_ids.GetRawText(),
                    evidenceQuotes = card.evidence_quotes.GetRawText(),
                    rationale = card.rationale
                }, cancellationToken: ct));

                if (updatedId is { } mid)
                {
                    mergedCount++;
                    created.Add((mid, card.action_type, title));
                }
                continue;
            }

            Guid? proposerId = Guid.TryParse(card.proposer_id, out var speaker) && speaker != Guid.Empty
                ? speaker : null;
            Guid? utteranceId = null;
            if (card.source_type == "voice" && card.meeting_id is null)
            {
                foreach (var item in card.source_ids.EnumerateArray())
                {
                    if (item.ValueKind != JsonValueKind.String || !Guid.TryParse(item.GetString(), out var idValue)
                        || idValue == Guid.Empty) continue;
                    utteranceId = idValue;
                    break;
                }
            }

            var cardId = await conn.ExecuteScalarAsync<Guid?>(new CommandDefinition(insertSql, new
            {
                workspaceId = batch.workspace_id,
                sourceType = card.source_type,
                sourceIds = card.source_ids.GetRawText(),
                actionType = card.action_type,
                assigneeId = string.IsNullOrWhiteSpace(card.assignee_id) ? "UNASSIGNED" : card.assignee_id,
                rationale = card.rationale,
                evidenceQuotes = card.evidence_quotes.GetRawText(),
                formJson,
                idempotencyKey = card.idempotency_key,
                proposerId,
                meetingId = card.meeting_id,
                utteranceId
            }, cancellationToken: ct));

            if (cardId is { } id)
            {
                insertedCount++;
                created.Add((id, card.action_type, title));
            }
        }

        var rtcInternalUrl = config["RtcServer:InternalUrl"];
        if (created.Count > 0 && !string.IsNullOrWhiteSpace(rtcInternalUrl))
        {
            _ = NotifyRtcAsync(rtcInternalUrl.TrimEnd('/'), expected, batch.workspace_id, created);
        }

        return StatusCode(StatusCodes.Status201Created, new { inserted = insertedCount, merged = mergedCount });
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
