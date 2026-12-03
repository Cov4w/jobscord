using Dapper;
using MainServer.Models;
using Npgsql;

namespace MainServer.Services;

public class WorkspaceRepository(IConfiguration config)
{
    private readonly string _connStr = config.GetConnectionString("DefaultConnection")!;

    public async Task<IEnumerable<WorkspaceDto>> GetMineAsync(Guid userId)
    {
        await using var conn = new NpgsqlConnection(_connStr);
        const string sql = """
            SELECT w.id AS Id, w.name AS Name, w.owner_id AS OwnerId, w.created_at AS CreatedAt
            FROM workspaces w
            JOIN workspace_members m ON m.workspace_id = w.id
            WHERE m.user_id = @UserId
            ORDER BY w.created_at;
            """;
        return await conn.QueryAsync<WorkspaceDto>(sql, new { UserId = userId });
    }

    // 워크스페이스 생성 + 만든 사람을 멤버로 등록 (트랜잭션)
    public async Task<WorkspaceDto> CreateAsync(Guid ownerId, string name)
    {
        await using var conn = new NpgsqlConnection(_connStr);
        await conn.OpenAsync();
        await using var tx = await conn.BeginTransactionAsync();

        var ws = await conn.QuerySingleAsync<WorkspaceDto>("""
            INSERT INTO workspaces (name, owner_id) VALUES (@Name, @OwnerId)
            RETURNING id AS Id, name AS Name, owner_id AS OwnerId, created_at AS CreatedAt;
            """, new { Name = name, OwnerId = ownerId }, tx);

        await conn.ExecuteAsync(
            "INSERT INTO workspace_members (workspace_id, user_id) VALUES (@WorkspaceId, @UserId);",
            new { WorkspaceId = ws.Id, UserId = ownerId }, tx);

        await tx.CommitAsync();
        return ws;
    }

    // 초대받은 워크스페이스 ID로 참가. 워크스페이스가 없으면 null
    public async Task<WorkspaceDto?> JoinAsync(Guid workspaceId, Guid userId)
    {
        await using var conn = new NpgsqlConnection(_connStr);
        var ws = await conn.QuerySingleOrDefaultAsync<WorkspaceDto>(
            "SELECT id AS Id, name AS Name, owner_id AS OwnerId, created_at AS CreatedAt FROM workspaces WHERE id = @Id;",
            new { Id = workspaceId });
        if (ws is null) return null;

        await conn.ExecuteAsync("""
            INSERT INTO workspace_members (workspace_id, user_id) VALUES (@WorkspaceId, @UserId)
            ON CONFLICT DO NOTHING;
            """, new { WorkspaceId = workspaceId, UserId = userId });
        return ws;
    }

    public async Task<bool> IsMemberAsync(Guid workspaceId, Guid userId)
    {
        await using var conn = new NpgsqlConnection(_connStr);
        return await conn.ExecuteScalarAsync<bool>(
            "SELECT EXISTS(SELECT 1 FROM workspace_members WHERE workspace_id = @WorkspaceId AND user_id = @UserId);",
            new { WorkspaceId = workspaceId, UserId = userId });
    }

    public async Task<IEnumerable<UserDto>> GetMembersAsync(Guid workspaceId)
    {
        await using var conn = new NpgsqlConnection(_connStr);
        const string sql = """
            SELECT u.id AS Id, u.github_username AS Login, u.display_name AS Name, u.github_avatar_url AS AvatarUrl
            FROM workspace_members m JOIN users u ON u.id = m.user_id
            WHERE m.workspace_id = @WorkspaceId
            ORDER BY u.github_username;
            """;
        return await conn.QueryAsync<UserDto>(sql, new { WorkspaceId = workspaceId });
    }
}
