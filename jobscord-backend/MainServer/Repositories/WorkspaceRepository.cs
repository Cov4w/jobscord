using Dapper;
using MainServer.Models;
using Npgsql;

namespace MainServer.Repositories;

public sealed class WorkspaceRepository(NpgsqlDataSource dataSource) : IWorkspaceRepository
{
    // 완료한 워크스페이스도 포함한다(D-9). 진행 중인 것을 먼저, 각각 만든 순서대로.
    public async Task<IReadOnlyList<WorkspaceListItem>> GetMineAsync(Guid userId, CancellationToken ct = default)
    {
        await using var conn = await dataSource.OpenConnectionAsync(ct);
        const string sql = """
            SELECT w.id AS Id,
                   w.name AS Name,
                   w.owner_id AS OwnerId,
                   w.created_at AS CreatedAt,
                   w.repository_url AS RepositoryUrl,
                   CASE WHEN m.is_pm THEN 'pm' ELSE 'member' END AS MyRole,
                   CASE WHEN w.archived_at IS NULL THEN 'active' ELSE 'completed' END AS Status,
                   w.category AS Category
            FROM workspaces w
            JOIN workspace_members m ON m.workspace_id = w.id
            WHERE m.user_id = @UserId
            ORDER BY w.archived_at IS NOT NULL, w.created_at;
            """;

        var cmd = new CommandDefinition(sql, new { UserId = userId }, cancellationToken: ct);
        return (await conn.QueryAsync<WorkspaceListItem>(cmd)).AsList();
    }

    // 워크스페이스 생성 + 만든 사람을 PM으로 등록 + 기본 채널 생성 (FN-002·FN-004, 한 트랜잭션이라 하나라도 실패하면 모두 취소)
    public async Task<WorkspaceDto> CreateAsync(Guid ownerId, string name, string? repositoryUrl, CancellationToken ct = default)
    {
        await using var conn = await dataSource.OpenConnectionAsync(ct);
        await using var tx = await conn.BeginTransactionAsync(ct);

        const string insertWorkspaceSql = """
            INSERT INTO workspaces (name, owner_id, repository_url)
            SELECT @Name, id, @RepositoryUrl FROM users WHERE id = @OwnerId AND deleted_at IS NULL FOR SHARE
            RETURNING id AS Id,
                      name AS Name,
                      owner_id AS OwnerId,
                      created_at AS CreatedAt,
                      repository_url AS RepositoryUrl;
            """;

        var ws = await conn.QuerySingleAsync<WorkspaceDto>(new CommandDefinition(
            insertWorkspaceSql,
            new { Name = name, OwnerId = ownerId, RepositoryUrl = repositoryUrl },
            tx,
            cancellationToken: ct));

        const string insertMemberSql = """
            INSERT INTO workspace_members (workspace_id, user_id, is_pm, role)
            VALUES (@WorkspaceId, @UserId, true, 'PM');
            """;

        await conn.ExecuteAsync(new CommandDefinition(
            insertMemberSql,
            new { WorkspaceId = ws.Id, UserId = ownerId },
            tx,
            cancellationToken: ct));

        // FN-004: 워크스페이스 내부 메뉴 중 DB가 필요한 채팅 채널과 회의(음성) 채널을 만든다.
        // 나머지 메뉴(일정표·목표·자료실·포트폴리오·설정)는 워크스페이스 ID로 바로 열리는 화면이다.
        await conn.ExecuteAsync(new CommandDefinition("""
            INSERT INTO channels (workspace_id, type, name)
            VALUES (@WorkspaceId, 'CHAT', '팀 대화'), (@WorkspaceId, 'VOICE', '회의');
            """,
            new { WorkspaceId = ws.Id },
            tx,
            cancellationToken: ct));

        await tx.CommitAsync(ct);
        return ws;
    }

    // 초대받은 워크스페이스 ID로 참가. 워크스페이스가 없으면 null
    public async Task<WorkspaceDto?> JoinAsync(Guid workspaceId, Guid userId, CancellationToken ct = default)
    {
        await using var conn = await dataSource.OpenConnectionAsync(ct);
        const string sql = """
            WITH active_user AS (
                SELECT id FROM users WHERE id = @userId AND deleted_at IS NULL FOR SHARE
            ), target AS (
                SELECT w.* FROM active_user CROSS JOIN workspaces w
                WHERE w.id = @workspaceId AND w.archived_at IS NULL FOR UPDATE OF w
            ), joined AS (
                INSERT INTO workspace_members (workspace_id, user_id)
                SELECT id, @userId FROM target ON CONFLICT DO NOTHING
            )
            SELECT id AS Id, name AS Name, owner_id AS OwnerId, created_at AS CreatedAt,
                   repository_url AS RepositoryUrl FROM target
            """;
        return await conn.QuerySingleOrDefaultAsync<WorkspaceDto>(new CommandDefinition(
            sql, new { workspaceId, userId }, cancellationToken: ct));
    }

    // 워크스페이스 연동 레포지토리 주소 수정 (null이면 연동 해제)
    public async Task<WorkspaceDto?> UpdateRepositoryUrlAsync(Guid workspaceId, string? repositoryUrl, CancellationToken ct = default)
    {
        await using var conn = await dataSource.OpenConnectionAsync(ct);
        const string sql = """
            UPDATE workspaces
            SET repository_url = @RepositoryUrl
            WHERE id = @WorkspaceId AND archived_at IS NULL
            RETURNING id AS Id,
                      name AS Name,
                      owner_id AS OwnerId,
                      created_at AS CreatedAt,
                      repository_url AS RepositoryUrl;
            """;

        var cmd = new CommandDefinition(
            sql,
            new { WorkspaceId = workspaceId, RepositoryUrl = repositoryUrl },
            cancellationToken: ct);

        return await conn.QuerySingleOrDefaultAsync<WorkspaceDto>(cmd);
    }

    // PM을 먼저, 그다음 이름순. 이메일은 읽지 않는다.
    public async Task<IReadOnlyList<WorkspaceMember>> GetMembersAsync(Guid workspaceId, CancellationToken ct = default)
    {
        await using var conn = await dataSource.OpenConnectionAsync(ct);
        const string sql = """
            SELECT u.id AS Id,
                   u.display_name AS Name,
                   COALESCE(u.avatar_url, u.github_avatar_url) AS AvatarUrl,
                   m.is_pm AS IsPm
            FROM workspace_members m
            JOIN users u ON u.id = m.user_id
            WHERE m.workspace_id = @WorkspaceId AND u.deleted_at IS NULL
            ORDER BY m.is_pm DESC, u.display_name, u.id;
            """;

        var cmd = new CommandDefinition(sql, new { WorkspaceId = workspaceId }, cancellationToken: ct);
        return (await conn.QueryAsync<WorkspaceMember>(cmd)).AsList();
    }

    // 멤버가 아니면 null. 완료한 워크스페이스도 PM 여부를 알려준다(재개·409 WORKSPACE_COMPLETED 판단용).
    public async Task<WorkspaceAccess?> AccessAsync(Guid workspaceId, Guid userId, CancellationToken ct)
    {
        await using var conn = await dataSource.OpenConnectionAsync(ct);
        return await conn.QuerySingleOrDefaultAsync<WorkspaceAccess>(new CommandDefinition("""
            SELECT m.is_pm AS IsPm, w.archived_at IS NOT NULL AS Completed
            FROM workspaces w
            JOIN workspace_members m ON m.workspace_id = w.id
            JOIN users u ON u.id = m.user_id AND u.deleted_at IS NULL
            WHERE w.id = @workspaceId AND m.user_id = @userId
            """, new { workspaceId, userId }, cancellationToken: ct));
    }

    private const string PmCondition = """
        w.id = @workspaceId AND w.archived_at IS NULL AND EXISTS (
            SELECT FROM workspace_members m JOIN users u ON u.id = m.user_id
            WHERE m.workspace_id = w.id AND m.user_id = @userId AND m.is_pm AND u.deleted_at IS NULL)
        """;

    public async Task<bool> IsPmAsync(Guid workspaceId, Guid userId, CancellationToken ct)
    {
        await using var conn = await dataSource.OpenConnectionAsync(ct);
        return await conn.ExecuteScalarAsync<bool>(new CommandDefinition(
            "SELECT true FROM workspaces w WHERE " + PmCondition, new { workspaceId, userId }, cancellationToken: ct));
    }

    // FN-003: 워크스페이스의 PM은 항상 1명이다. 다른 멤버를 지정하면 위임이 되고 기존 PM은 일반 멤버가 된다.
    public static string? ValidatePms(Guid[] ids, HashSet<Guid> members)
    {
        if (ids.Length != 1) return "SINGLE_PM_REQUIRED";
        return members.Contains(ids[0]) ? null : "INVALID_MEMBER";
    }

    public async Task<string?> UpdatePmsAsync(Guid workspaceId, Guid actor, Guid[] ids, CancellationToken ct)
    {
        using var scope = new System.Transactions.TransactionScope(System.Transactions.TransactionScopeOption.Required,
            new System.Transactions.TransactionOptions { IsolationLevel = System.Transactions.IsolationLevel.ReadCommitted },
            System.Transactions.TransactionScopeAsyncFlowOption.Enabled);
        await using var conn = await dataSource.OpenConnectionAsync(ct);
        var completed = await conn.ExecuteScalarAsync<bool?>(new CommandDefinition(
            "SELECT archived_at IS NOT NULL FROM workspaces WHERE id = @workspaceId FOR UPDATE",
            new { workspaceId }, cancellationToken: ct));
        var members = (await conn.QueryAsync<(Guid Id, bool IsPm)>(new CommandDefinition("""
            SELECT m.user_id, m.is_pm FROM workspace_members m
            JOIN users u ON u.id = m.user_id
            WHERE m.workspace_id = @workspaceId AND u.deleted_at IS NULL
            FOR UPDATE OF m
            """, new { workspaceId }, cancellationToken: ct))).AsList();
        if (completed is null || !members.Contains((actor, true))) return "FORBIDDEN";
        if (completed == true) return "WORKSPACE_COMPLETED";
        var error = ValidatePms(ids, members.Select(m => m.Id).ToHashSet());
        if (error != null) return error;
        // PM 1명 유일 인덱스(006 role·007 is_pm)는 행마다 검사하므로 기존 PM을 먼저 내리고 새 PM을 올린다.
        // is_pm(001)과 role(006)을 함께 바꿔 두 컬럼이 어긋나지 않게 한다.
        var args = new { workspaceId, pm = ids[0] };
        await conn.ExecuteAsync(new CommandDefinition("""
            UPDATE workspace_members SET is_pm = false, role = 'MEMBER'
            WHERE workspace_id = @workspaceId AND (is_pm OR role = 'PM') AND user_id <> @pm
            """, args, cancellationToken: ct));
        await conn.ExecuteAsync(new CommandDefinition("""
            UPDATE workspace_members SET is_pm = true, role = 'PM' WHERE workspace_id = @workspaceId AND user_id = @pm
            """, args, cancellationToken: ct));
        scope.Complete();
        return null;
    }

    public async Task<Invite?> IssueAsync(Guid workspaceId, DateTime? expiresAt, Guid? requestId, CancellationToken ct)
    {
        await using var conn = await dataSource.OpenConnectionAsync(ct);
        return await conn.QuerySingleOrDefaultAsync<Invite>(new CommandDefinition("""
            WITH cancelled AS (
                UPDATE workspace_invites i SET cancelled_at = clock_timestamp()
                FROM workspace_invite_reissue_requests r
                WHERE r.id = @requestId AND r.invite_id = i.id AND i.workspace_id = @workspaceId
                  AND r.approved_at IS NULL AND i.cancelled_at IS NULL AND i.expires_at <= clock_timestamp()
                RETURNING r.id
            ), approved AS (
                UPDATE workspace_invite_reissue_requests SET approved_at = now()
                WHERE id IN (SELECT id FROM cancelled) RETURNING id
            )
            INSERT INTO workspace_invites(workspace_id, expires_at)
            SELECT @workspaceId, COALESCE(@expiresAt, clock_timestamp() + interval '24 hours')
            WHERE (@requestId::uuid IS NULL AND @expiresAt > clock_timestamp()) OR EXISTS (SELECT FROM approved)
            RETURNING id, expires_at AS ExpiresAt
            """, new { workspaceId, expiresAt, requestId }, cancellationToken: ct));
    }

    public async Task<bool> CancelAsync(Guid workspaceId, Guid inviteId, CancellationToken ct)
    {
        await using var conn = await dataSource.OpenConnectionAsync(ct);
        return await conn.ExecuteAsync(new CommandDefinition("""
            UPDATE workspace_invites SET cancelled_at = clock_timestamp()
            WHERE id = @inviteId AND workspace_id = @workspaceId AND cancelled_at IS NULL
            """, new { workspaceId, inviteId }, cancellationToken: ct)) == 1;
    }

    // null = missing invite, empty UUID = state conflict
    public async Task<Guid?> RequestAsync(Guid inviteId, Guid userId, bool reissue, CancellationToken ct)
    {
        await using var conn = await dataSource.OpenConnectionAsync(ct);
        var table = reissue ? "workspace_invite_reissue_requests" : "workspace_join_requests";
        return await conn.ExecuteScalarAsync<Guid?>(new CommandDefinition($"""
            WITH invite AS (
                SELECT i.* FROM workspace_invites i JOIN workspaces w ON w.id = i.workspace_id
                WHERE i.id = @inviteId AND w.archived_at IS NULL FOR SHARE OF i, w
            ), requested AS (
                INSERT INTO {table}(invite_id, user_id)
                SELECT id, @userId FROM invite
                WHERE cancelled_at IS NULL AND (expires_at <= clock_timestamp()) = @reissue
                  AND NOT EXISTS (SELECT FROM workspace_members m
                      WHERE m.workspace_id = invite.workspace_id AND m.user_id = @userId)
                ON CONFLICT (invite_id, user_id) DO UPDATE SET user_id = EXCLUDED.user_id
                RETURNING id
            )
            SELECT COALESCE((SELECT id FROM requested), @empty) FROM invite
            """, new { inviteId, userId, reissue, empty = Guid.Empty }, cancellationToken: ct));
    }

    public async Task<Guid?> ApproveJoinAsync(Guid workspaceId, Guid requestId, CancellationToken ct)
    {
        await using var conn = await dataSource.OpenConnectionAsync(ct);
        return await conn.ExecuteScalarAsync<Guid?>(new CommandDefinition("""
            WITH candidate AS (
                SELECT u.id FROM workspace_join_requests r JOIN workspace_invites i ON i.id = r.invite_id
                JOIN users u ON u.id = r.user_id
                WHERE r.id = @requestId AND i.workspace_id = @workspaceId AND r.approved_at IS NULL AND r.rejected_at IS NULL
                  AND i.cancelled_at IS NULL AND i.expires_at > clock_timestamp() AND u.deleted_at IS NULL
                FOR SHARE OF u SKIP LOCKED
            ), joined AS (
                INSERT INTO workspace_members(workspace_id, user_id)
                SELECT @workspaceId, id FROM candidate ON CONFLICT DO NOTHING RETURNING user_id
            )
            UPDATE workspace_join_requests SET approved_at = now()
            WHERE id = @requestId AND user_id IN (SELECT user_id FROM joined) RETURNING user_id
            """, new { workspaceId, requestId }, cancellationToken: ct));
    }

    public async Task<bool> ArchiveAsync(Guid workspaceId, string category, CancellationToken ct)
    {
        await using var conn = await dataSource.OpenConnectionAsync(ct);
        return await conn.ExecuteAsync(new CommandDefinition("""
            UPDATE workspaces SET category = @category, archived_at = now(), status = 'COMPLETED', completed_at = now()
            WHERE id = @workspaceId AND archived_at IS NULL
            """, new { workspaceId, category }, cancellationToken: ct)) == 1;
    }

    // D-9: PM이 완료한 워크스페이스를 다시 진행 중으로 돌린다. 분류(category)는 다음 완료 때 다시 입력한다.
    public async Task<bool> ReopenAsync(Guid workspaceId, CancellationToken ct)
    {
        await using var conn = await dataSource.OpenConnectionAsync(ct);
        return await conn.ExecuteAsync(new CommandDefinition("""
            UPDATE workspaces SET archived_at = NULL, status = 'ACTIVE', completed_at = NULL
            WHERE id = @workspaceId AND archived_at IS NOT NULL
            """, new { workspaceId }, cancellationToken: ct)) == 1;
    }

    public async Task<IReadOnlyList<ArchivedWorkspace>> ArchivesAsync(Guid userId, string? category, CancellationToken ct)
    {
        await using var conn = await dataSource.OpenConnectionAsync(ct);
        return (await conn.QueryAsync<ArchivedWorkspace>(new CommandDefinition("""
            SELECT w.id AS workspace_id, w.name, w.category FROM workspaces w
            JOIN workspace_members m ON m.workspace_id = w.id
            WHERE m.user_id = @userId AND w.archived_at IS NOT NULL
              AND (@category::text IS NULL OR w.category = @category)
            ORDER BY w.archived_at DESC
            """, new { userId, category }, cancellationToken: ct))).AsList();
    }

    public async Task<AiConfig?> AiConfigAsync(Guid workspaceId, Guid userId, AiConfigRequest? patch, CancellationToken ct)
    {
        await using var conn = await dataSource.OpenConnectionAsync(ct);
        const string fields = "COALESCE(ai_provider, 'local_pc2') AS Provider, COALESCE(ai_model, 'qwen4') AS Model, ai_model IS NOT NULL AS Configured";
        var sql = patch is null ? "SELECT " + fields + " FROM workspaces w WHERE " + PmCondition :
            "UPDATE workspaces w SET ai_provider = @provider, ai_model = @model WHERE " + PmCondition + " RETURNING " + fields;
        return await conn.QuerySingleOrDefaultAsync<AiConfig>(new CommandDefinition(sql,
            new { workspaceId, userId, provider = patch?.Provider, model = patch?.Model }, cancellationToken: ct));
    }
}
