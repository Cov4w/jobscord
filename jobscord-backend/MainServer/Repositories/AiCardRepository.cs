using System.Text.Json;
using Dapper;
using MainServer.Models;
using Npgsql;

namespace MainServer.Repositories;

public sealed class AiCardRepository(NpgsqlDataSource source) : IAiCardRepository
{
    private const string Card = """
        jsonb_build_object('card_id', id, 'workspace_id', workspace_id, 'source_type', source_type,
            'source_ids', source_ids, 'action_type', action_type, 'status', status, 'assignee_id', assignee_id,
            'proposal', form_json, 'rationale', rationale, 'evidence_quotes', evidence_quotes,
            'version', version, 'idempotency_key', idempotency_key, 'execution_status', execution_status)::text
        """;

    private static ApprovalCard Parse(string json, DateTimeOffset createdAt)
    {
        var card = JsonSerializer.Deserialize<ApprovalCard>(json)!;
        return card with { view = CardView.From(card, createdAt) };
    }

    public async Task<IReadOnlyList<ApprovalCard>> ListAsync(Guid workspaceId, string? status, string? sourceType, CancellationToken ct)
    {
        await using var conn = await source.OpenConnectionAsync(ct);
        var rows = await conn.QueryAsync<(string Json, DateTimeOffset CreatedAt)>(new CommandDefinition($"""
            SELECT {Card}, created_at FROM approval_cards
            WHERE workspace_id = @workspaceId
              AND (@status::text IS NULL OR status = @status)
              AND (@sourceType::text IS NULL OR source_type = @sourceType)
              AND NOT (source_type = 'voice' AND action_type IN ('create_event', 'update_event'))
              AND NOT (status = 'pending' AND created_at < now() - interval '30 days')
            ORDER BY created_at DESC, id
            """, new { workspaceId, status, sourceType }, cancellationToken: ct));
        return rows.Select(row => Parse(row.Json, row.CreatedAt)).ToList();
    }

    public async Task<CardDetail?> GetAsync(Guid workspaceId, Guid cardId, CancellationToken ct)
    {
        await using var conn = await source.OpenConnectionAsync(ct);
        var row = await conn.QuerySingleOrDefaultAsync<(string Json, string? Execution, DateTimeOffset CreatedAt)>(new CommandDefinition($"""
            SELECT {Card}, execution_status, created_at FROM approval_cards WHERE workspace_id = @workspaceId AND id = @cardId
            """, new { workspaceId, cardId }, cancellationToken: ct));
        if (row.Json is null) return null;
        var card = Parse(row.Json, row.CreatedAt);
        return new(card, card.proposal, row.Execution);
    }

    public Task<ApprovalCard?> UpdateAsync(Guid workspaceId, Guid cardId, EditCard edit, bool approve, CancellationToken ct) =>
        WriteAsync("""
            UPDATE approval_cards SET form_json = COALESCE(@form::jsonb, form_json),
                assignee_id = COALESCE(@form::jsonb ->> 'assignee_id', assignee_id),
                status = CASE WHEN @approve THEN 'approved' ELSE status END,
                execution_status = CASE WHEN @approve THEN 'queued' ELSE execution_status END,
                version = version + 1, updated_at = now()
            WHERE workspace_id = @workspaceId AND id = @cardId AND status = 'pending'
              AND created_at >= now() - interval '30 days' AND version = @expected_version
            """, new { workspaceId, cardId, edit.expected_version, form = edit.form?.GetRawText(), approve }, ct);

    public Task<ApprovalCard?> RejectAsync(Guid workspaceId, Guid cardId, RejectCard request, CancellationToken ct) =>
        WriteAsync("""
            UPDATE approval_cards SET status = 'rejected', reject_reason = @reason, version = version + 1, updated_at = now()
            WHERE workspace_id = @workspaceId AND id = @cardId AND status = 'pending'
              AND created_at >= now() - interval '30 days' AND version = @expected_version
            """, new { workspaceId, cardId, request.expected_version, request.reason }, ct);

    public Task<ApprovalCard?> CorrectAsync(Guid workspaceId, Guid cardId, RejectCard request, CancellationToken ct) =>
        WriteAsync("""
            UPDATE approval_cards SET status = 'rejected', reject_reason = COALESCE(@reason, 'FP_CORRECT'),
                version = version + 1, updated_at = now()
            WHERE workspace_id = @workspaceId AND id = @cardId AND source_type = 'chat' AND status = 'pending'
              AND created_at >= now() - interval '30 days' AND version = @expected_version
            """, new { workspaceId, cardId, request.expected_version, request.reason }, ct);

    public Task<ApprovalCard?> RetryAsync(Guid workspaceId, Guid cardId, RetryCard request, CancellationToken ct) =>
        WriteAsync("""
            UPDATE approval_cards SET execution_status = CASE WHEN execution_status = 'failed' THEN 'queued' ELSE execution_status END,
                updated_at = now()
            WHERE workspace_id = @workspaceId AND id = @cardId AND status = 'approved'
              AND execution_status IN ('failed', 'unknown_result')
              AND version = @expected_version AND idempotency_key = @event_id
            """, new { workspaceId, cardId, request.expected_version, request.event_id }, ct);

    private const string Job = """
        idempotency_key AS IdempotencyKey, tool_name AS ToolName, status, retry_count AS RetryCount,
        result_id AS ResultId, last_error AS LastError
        """;

    public async Task<SyncJob?> GetSyncJobAsync(Guid workspaceId, string idempotencyKey, CancellationToken ct)
    {
        await using var conn = await source.OpenConnectionAsync(ct);
        return await conn.QuerySingleOrDefaultAsync<SyncJob>(new CommandDefinition($"""
            SELECT {Job} FROM external_sync_jobs WHERE workspace_id = @workspaceId AND idempotency_key = @idempotencyKey
            """, new { workspaceId, idempotencyKey }, cancellationToken: ct));
    }

    public async Task<SyncJob> UpsertSyncJobAsync(Guid workspaceId, Guid cardId, string toolName, string idempotencyKey, CancellationToken ct)
    {
        await using var conn = await source.OpenConnectionAsync(ct);
        return await conn.QuerySingleAsync<SyncJob>(new CommandDefinition($"""
            INSERT INTO external_sync_jobs AS j (workspace_id, approval_card_id, tool_name, idempotency_key)
            VALUES (@workspaceId, @cardId, @toolName, @idempotencyKey)
            ON CONFLICT (idempotency_key) DO UPDATE SET retry_count = j.retry_count + CASE WHEN j.status = 'failed' THEN 1 ELSE 0 END
            WHERE j.workspace_id = @workspaceId AND j.approval_card_id = @cardId
            RETURNING {Job}
            """, new { workspaceId, cardId, toolName, idempotencyKey }, cancellationToken: ct));
    }

    public Task<ApprovalCard?> RecordExecutionResultAsync(Guid workspaceId, Guid cardId, string idempotencyKey,
        string jobStatus, string? resultId, string? lastError, CancellationToken ct) =>
        WriteAsync("""
            WITH recorded AS (
                UPDATE external_sync_jobs SET status = @jobStatus, result_id = @resultId, last_error = @lastError, updated_at = now()
                WHERE workspace_id = @workspaceId AND approval_card_id = @cardId AND idempotency_key = @idempotencyKey
                  AND status IN ('queued', 'failed')
                RETURNING approval_card_id
            )
            UPDATE approval_cards SET status = CASE WHEN @jobStatus = 'executed' THEN 'executed' ELSE 'approved' END,
                execution_status = @jobStatus, updated_at = now()
            WHERE workspace_id = @workspaceId AND id = @cardId AND idempotency_key = @idempotencyKey AND status = 'approved'
              AND (EXISTS (SELECT FROM recorded) OR NOT EXISTS (
                  SELECT FROM external_sync_jobs WHERE idempotency_key = @idempotencyKey))
            """, new { workspaceId, cardId, idempotencyKey, jobStatus, resultId, lastError }, ct);

    private async Task<ApprovalCard?> WriteAsync(string sql, object args, CancellationToken ct)
    {
        await using var conn = await source.OpenConnectionAsync(ct);
        var row = await conn.QuerySingleOrDefaultAsync<(string Json, DateTimeOffset CreatedAt)>(new CommandDefinition(
            sql + " RETURNING " + Card + ", created_at", args, cancellationToken: ct));
        return row.Json is null ? null : Parse(row.Json, row.CreatedAt);
    }
}
