using Dapper;
using MainServer.Models;
using Npgsql;

namespace MainServer.Repositories;

public sealed class WorkspaceRepository(NpgsqlDataSource dataSource) : IWorkspaceRepository
{
    public async Task<IReadOnlyList<WorkspaceDto>> GetMineAsync(Guid userId, CancellationToken ct = default)
    {
        await using var conn = await dataSource.OpenConnectionAsync(ct);
        const string sql = """
            SELECT w.id AS Id, w.name AS Name, w.owner_id AS OwnerId, w.created_at AS CreatedAt
            FROM workspaces w
            JOIN workspace_members m ON m.workspace_id = w.id
            WHERE m.user_id = @UserId
            ORDER BY w.created_at;
            """;

        var cmd = new CommandDefinition(sql, new { UserId = userId }, cancellationToken: ct);
        return (await conn.QueryAsync<WorkspaceDto>(cmd)).AsList();
    }

    // 워크스페이스 생성 + 만든 사람을 멤버로 등록 (트랜잭션)
    public async Task<WorkspaceDto> CreateAsync(Guid ownerId, string name, CancellationToken ct = default)
    {
        await using var conn = await dataSource.OpenConnectionAsync(ct);
        await using var tx = await conn.BeginTransactionAsync(ct);

        const string insertWorkspaceSql = """
            INSERT INTO workspaces (name, owner_id)
            VALUES (@Name, @OwnerId)
            RETURNING id AS Id, name AS Name, owner_id AS OwnerId, created_at AS CreatedAt;
            """;

        var ws = await conn.QuerySingleAsync<WorkspaceDto>(new CommandDefinition(
            insertWorkspaceSql,
            new { Name = name, OwnerId = ownerId },
            tx,
            cancellationToken: ct));

        const string insertMemberSql = """
            INSERT INTO workspace_members (workspace_id, user_id)
            VALUES (@WorkspaceId, @UserId);
            """;

        await conn.ExecuteAsync(new CommandDefinition(
            insertMemberSql,
            new { WorkspaceId = ws.Id, UserId = ownerId },
            tx,
            cancellationToken: ct));

        await tx.CommitAsync(ct);
        return ws;
    }

    // 초대받은 워크스페이스 ID로 참가. 워크스페이스가 없으면 null
    public async Task<WorkspaceDto?> JoinAsync(Guid workspaceId, Guid userId, CancellationToken ct = default)
    {
        await using var conn = await dataSource.OpenConnectionAsync(ct);
        const string selectSql = """
            SELECT id AS Id, name AS Name, owner_id AS OwnerId, created_at AS CreatedAt
            FROM workspaces
            WHERE id = @Id;
            """;

        var ws = await conn.QuerySingleOrDefaultAsync<WorkspaceDto>(new CommandDefinition(
            selectSql,
            new { Id = workspaceId },
            cancellationToken: ct));

        if (ws is null) return null;

        const string insertMemberSql = """
            INSERT INTO workspace_members (workspace_id, user_id)
            VALUES (@WorkspaceId, @UserId)
            ON CONFLICT DO NOTHING;
            """;

        await conn.ExecuteAsync(new CommandDefinition(
            insertMemberSql,
            new { WorkspaceId = workspaceId, UserId = userId },
            cancellationToken: ct));

        return ws;
    }

    public async Task<IReadOnlyList<UserDto>> GetMembersAsync(Guid workspaceId, CancellationToken ct = default)
    {
        await using var conn = await dataSource.OpenConnectionAsync(ct);
        const string sql = """
            SELECT u.id AS Id, u.github_username AS Login, u.display_name AS Name, u.github_avatar_url AS AvatarUrl
            FROM workspace_members m
            JOIN users u ON u.id = m.user_id
            WHERE m.workspace_id = @WorkspaceId
            ORDER BY u.github_username;
            """;

        var cmd = new CommandDefinition(sql, new { WorkspaceId = workspaceId }, cancellationToken: ct);
        return (await conn.QueryAsync<UserDto>(cmd)).AsList();
    }
}
