using Dapper;
using Npgsql;

namespace Jobscord.Shared.Repositories;

public sealed class WorkspaceMembershipRepository(NpgsqlDataSource dataSource) : IWorkspaceMembershipRepository
{
    public async Task<bool> IsMemberAsync(Guid workspaceId, Guid userId, CancellationToken ct = default)
    {
        await using var conn = await dataSource.OpenConnectionAsync(ct);
        const string sql = """
            SELECT EXISTS(
                SELECT 1
                FROM workspace_members
                WHERE workspace_id = @WorkspaceId AND user_id = @UserId
            );
            """;

        var cmd = new CommandDefinition(sql, new { WorkspaceId = workspaceId, UserId = userId }, cancellationToken: ct);
        return await conn.ExecuteScalarAsync<bool>(cmd);
    }
}
