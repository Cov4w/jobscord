using Dapper;
using MainServer.Models;
using Npgsql;

namespace MainServer.Repositories;

public sealed class JoinRequestRepository(NpgsqlDataSource source) : IJoinRequestRepository
{
    public async Task<IReadOnlyList<PendingRequest>> ListAsync(Guid workspaceId, bool reissue, CancellationToken ct)
    {
        var table = reissue ? "workspace_invite_reissue_requests" : "workspace_join_requests";
        await using var conn = await source.OpenConnectionAsync(ct);
        return (await conn.QueryAsync<PendingRequest>(new CommandDefinition($"""
            SELECT r.id AS request_id, r.invite_id, r.user_id, u.display_name AS name,
                   COALESCE(u.avatar_url, u.github_avatar_url) AS avatar_url
            FROM {table} r JOIN workspace_invites i ON i.id = r.invite_id
            JOIN users u ON u.id = r.user_id
            WHERE i.workspace_id = @workspaceId AND u.deleted_at IS NULL AND r.approved_at IS NULL
              {(reissue ? "" : "AND r.rejected_at IS NULL")}
            ORDER BY r.id
            """, new { workspaceId }, cancellationToken: ct))).AsList();
    }

    public async Task<bool> RejectAsync(Guid workspaceId, Guid requestId, CancellationToken ct)
    {
        await using var conn = await source.OpenConnectionAsync(ct);
        return await conn.ExecuteAsync(new CommandDefinition("""
            UPDATE workspace_join_requests r SET rejected_at = now()
            FROM workspace_invites i
            WHERE i.id = r.invite_id AND i.workspace_id = @workspaceId AND r.id = @requestId
              AND r.approved_at IS NULL AND r.rejected_at IS NULL
            """, new { workspaceId, requestId }, cancellationToken: ct)) == 1;
    }
}
