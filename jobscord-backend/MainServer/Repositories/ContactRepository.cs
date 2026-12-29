using Dapper;
using MainServer.Models;
using Npgsql;

namespace MainServer.Repositories;

// WBS 4.4 연락처. 테이블: Sql/004_contacts.sql, 005_contact_requests_members_only.sql
public sealed class ContactRepository(NpgsqlDataSource source) : IContactRepository
{
    // 어느 한쪽이라도 차단했으면 서로 보이지 않는다.
    private static string Blocked(string a, string b) => $"""
        EXISTS (SELECT FROM user_blocks x
                WHERE (x.blocker_id = {a} AND x.blocked_id = {b}) OR (x.blocker_id = {b} AND x.blocked_id = {a}))
        """;

    private const string Avatar = "COALESCE(u.avatar_url, u.github_avatar_url)";

    // [Mutation] 요청은 이미 TransactionScope 안에서 실행된다(MutationAttribute). 그때는 그 트랜잭션을 그대로 쓴다.
    private static async Task<NpgsqlTransaction?> Begin(NpgsqlConnection conn, CancellationToken ct) =>
        System.Transactions.Transaction.Current is null ? await conn.BeginTransactionAsync(ct) : null;

    public async Task SendRequestAsync(Guid senderId, string email, string? message, CancellationToken ct)
    {
        await using var conn = await source.OpenConnectionAsync(ct);
        await using var tx = await Begin(conn, ct);
        CommandDefinition Cmd(string sql) => new(sql, new { senderId, email, message }, tx, cancellationToken: ct);

        // 상대가 이미 나에게 요청을 보냈다면 새 요청 대신 그 요청을 수락한다.
        var reverse = await conn.ExecuteScalarAsync<Guid?>(Cmd($"""
            SELECT r.id FROM contact_requests r
            JOIN users me ON me.id = @senderId AND me.deleted_at IS NULL
            JOIN users s ON s.id = r.sender_id AND s.deleted_at IS NULL
            WHERE r.status = 'pending' AND r.recipient_id = me.id
              AND lower(s.email) = lower(@email) AND s.id <> me.id AND NOT {Blocked("me.id", "s.id")}
            LIMIT 1
            """));
        if (reverse is { } id)
        {
            await AcceptAsync(conn, tx, senderId, id, ct);
        }
        else
        {
            // FN-005: 가입한 회원에게만 발송한다(recipient_id). 미가입 주소와 차단 관계는 발송하지 않고
            // 보낸 사람의 목록에만 남겨, 어느 경우든 응답과 보낸 요청 목록이 같아 가입 여부가 드러나지 않는다.
            await conn.ExecuteAsync(Cmd($"""
                INSERT INTO contact_requests (sender_id, recipient_email, recipient_id, message)
                SELECT me.id, @email, CASE WHEN NOT {Blocked("me.id", "r.id")} THEN r.id END, @message
                FROM users me
                LEFT JOIN users r ON lower(r.email) = lower(@email) AND r.deleted_at IS NULL
                WHERE me.id = @senderId AND me.deleted_at IS NULL
                  AND lower(COALESCE(me.email, '')) <> lower(@email)
                  AND NOT EXISTS (SELECT FROM contacts c JOIN users u ON u.id = c.contact_id
                                  WHERE c.user_id = me.id AND lower(u.email) = lower(@email))
                LIMIT 1
                ON CONFLICT (sender_id, lower(recipient_email)) WHERE status = 'pending'
                DO UPDATE SET message = EXCLUDED.message, recipient_id = EXCLUDED.recipient_id, created_at = now()
                """));
        }
        if (tx is not null) await tx.CommitAsync(ct);
    }

    public async Task<IReadOnlyList<ReceivedContactRequest>> ReceivedAsync(Guid userId, CancellationToken ct)
    {
        await using var conn = await source.OpenConnectionAsync(ct);
        return (await conn.QueryAsync<ReceivedContactRequest>(new CommandDefinition($"""
            SELECT r.id AS request_id, u.id AS user_id, u.display_name AS name, {Avatar} AS avatar_url,
                   r.message, r.created_at
            FROM contact_requests r
            JOIN users me ON me.id = @userId AND me.deleted_at IS NULL
            JOIN users u ON u.id = r.sender_id AND u.deleted_at IS NULL
            WHERE r.status = 'pending' AND r.recipient_id = me.id AND u.id <> me.id
              AND NOT {Blocked("me.id", "u.id")}
              AND NOT EXISTS (SELECT FROM contacts c WHERE c.user_id = me.id AND c.contact_id = u.id)
            ORDER BY r.created_at DESC
            """, new { userId }, cancellationToken: ct))).AsList();
    }

    public async Task<IReadOnlyList<SentContactRequest>> SentAsync(Guid userId, CancellationToken ct)
    {
        await using var conn = await source.OpenConnectionAsync(ct);
        return (await conn.QueryAsync<SentContactRequest>(new CommandDefinition("""
            SELECT id AS request_id, recipient_email AS email, status, created_at
            FROM contact_requests WHERE sender_id = @userId
            ORDER BY created_at DESC LIMIT 100
            """, new { userId }, cancellationToken: ct))).AsList();
    }

    public async Task<bool> AcceptRequestAsync(Guid userId, Guid requestId, CancellationToken ct)
    {
        await using var conn = await source.OpenConnectionAsync(ct);
        await using var tx = await Begin(conn, ct);
        var ok = await AcceptAsync(conn, tx, userId, requestId, ct);
        if (tx is not null) await tx.CommitAsync(ct);
        return ok;
    }

    private static async Task<bool> AcceptAsync(NpgsqlConnection conn, NpgsqlTransaction? tx, Guid userId, Guid requestId, CancellationToken ct) =>
        await conn.ExecuteScalarAsync<long>(new CommandDefinition($"""
            WITH accepted AS (
                UPDATE contact_requests r SET status = 'accepted', responded_at = now()
                FROM users me, users s
                WHERE r.id = @requestId AND r.status = 'pending'
                  AND me.id = @userId AND me.deleted_at IS NULL AND r.recipient_id = me.id
                  AND s.id = r.sender_id AND s.deleted_at IS NULL AND s.id <> me.id
                  AND NOT {Blocked("me.id", "s.id")}
                RETURNING r.sender_id
            ), mutual AS (
                INSERT INTO contacts (user_id, contact_id)
                SELECT @userId, sender_id FROM accepted UNION ALL SELECT sender_id, @userId FROM accepted
                ON CONFLICT DO NOTHING
            ), reverse AS (
                UPDATE contact_requests r SET status = 'accepted', responded_at = now()
                FROM accepted a
                WHERE r.sender_id = @userId AND r.status = 'pending' AND r.recipient_id = a.sender_id
            )
            SELECT count(*) FROM accepted
            """, new { userId, requestId }, tx, cancellationToken: ct)) == 1;

    public async Task<bool> RejectRequestAsync(Guid userId, Guid requestId, CancellationToken ct)
    {
        await using var conn = await source.OpenConnectionAsync(ct);
        return await conn.ExecuteAsync(new CommandDefinition("""
            UPDATE contact_requests r SET status = 'rejected', responded_at = now()
            FROM users me
            WHERE r.id = @requestId AND r.status = 'pending'
              AND me.id = @userId AND me.deleted_at IS NULL AND r.recipient_id = me.id
            """, new { userId, requestId }, cancellationToken: ct)) == 1;
    }

    public async Task<IReadOnlyList<ContactUser>> ContactsAsync(Guid userId, CancellationToken ct)
    {
        await using var conn = await source.OpenConnectionAsync(ct);
        return (await conn.QueryAsync<ContactUser>(new CommandDefinition($"""
            SELECT u.id AS user_id, u.display_name AS name, {Avatar} AS avatar_url
            FROM contacts c JOIN users u ON u.id = c.contact_id AND u.deleted_at IS NULL
            WHERE c.user_id = @userId AND NOT {Blocked("@userId", "u.id")}
            ORDER BY u.display_name NULLS LAST, u.id
            """, new { userId }, cancellationToken: ct))).AsList();
    }

    public async Task RemoveContactAsync(Guid userId, Guid contactId, CancellationToken ct)
    {
        await using var conn = await source.OpenConnectionAsync(ct);
        await conn.ExecuteAsync(new CommandDefinition("""
            DELETE FROM contacts
            WHERE (user_id = @userId AND contact_id = @contactId) OR (user_id = @contactId AND contact_id = @userId)
            """, new { userId, contactId }, cancellationToken: ct));
    }

    public async Task<IReadOnlyList<ContactUser>> BlocksAsync(Guid userId, CancellationToken ct)
    {
        await using var conn = await source.OpenConnectionAsync(ct);
        return (await conn.QueryAsync<ContactUser>(new CommandDefinition($"""
            SELECT u.id AS user_id, u.display_name AS name, {Avatar} AS avatar_url
            FROM user_blocks b JOIN users u ON u.id = b.blocked_id
            WHERE b.blocker_id = @userId
            ORDER BY b.created_at DESC
            """, new { userId }, cancellationToken: ct))).AsList();
    }

    public async Task<bool> IsBlockedAsync(Guid userId, Guid targetId, CancellationToken ct)
    {
        await using var conn = await source.OpenConnectionAsync(ct);
        return await conn.ExecuteScalarAsync<bool>(new CommandDefinition(
            "SELECT EXISTS (SELECT FROM user_blocks WHERE blocker_id = @userId AND blocked_id = @targetId)",
            new { userId, targetId }, cancellationToken: ct));
    }

    // 대기 중인 친구 요청·팀 초대는 상태를 바꾸지 않고 숨기기만 한다(상대에게 차단 사실을 알리지 않기 위해).
    public async Task<bool> BlockAsync(Guid userId, Guid targetId, CancellationToken ct)
    {
        await using var conn = await source.OpenConnectionAsync(ct);
        return await conn.ExecuteScalarAsync<long>(new CommandDefinition("""
            WITH target AS (SELECT id FROM users WHERE id = @targetId AND id <> @userId),
            blocked AS (
                INSERT INTO user_blocks (blocker_id, blocked_id) SELECT @userId, id FROM target ON CONFLICT DO NOTHING
            ), removed AS (
                DELETE FROM contacts
                WHERE (user_id = @userId AND contact_id IN (SELECT id FROM target))
                   OR (contact_id = @userId AND user_id IN (SELECT id FROM target))
            )
            SELECT count(*) FROM target
            """, new { userId, targetId }, cancellationToken: ct)) == 1;
    }

    public async Task UnblockAsync(Guid userId, Guid targetId, CancellationToken ct)
    {
        await using var conn = await source.OpenConnectionAsync(ct);
        await conn.ExecuteAsync(new CommandDefinition(
            "DELETE FROM user_blocks WHERE blocker_id = @userId AND blocked_id = @targetId",
            new { userId, targetId }, cancellationToken: ct));
    }

    public async Task<(InviteContactResult Result, Guid InvitationId)> InviteAsync(Guid workspaceId, Guid inviterId, Guid inviteeId, CancellationToken ct)
    {
        await using var conn = await source.OpenConnectionAsync(ct);
        await using var tx = await Begin(conn, ct);
        CommandDefinition Cmd(string sql) => new(sql, new { workspaceId, inviterId, inviteeId }, tx, cancellationToken: ct);

        if (!await conn.ExecuteScalarAsync<bool>(Cmd($"""
            SELECT EXISTS (SELECT FROM contacts c JOIN users u ON u.id = c.contact_id AND u.deleted_at IS NULL
                           WHERE c.user_id = @inviterId AND c.contact_id = @inviteeId AND NOT {Blocked("@inviterId", "@inviteeId")})
            """)))
            return (InviteContactResult.NotContact, Guid.Empty);

        if (await conn.ExecuteScalarAsync<bool>(Cmd(
            "SELECT EXISTS (SELECT FROM workspace_members WHERE workspace_id = @workspaceId AND user_id = @inviteeId)")))
            return (InviteContactResult.AlreadyMember, Guid.Empty);

        // 이미 보낸 유효한 초대가 있으면 그대로 돌려준다. 만료된 초대는 정리하고 새로 보낸다.
        var existing = await conn.ExecuteScalarAsync<Guid?>(Cmd("""
            SELECT i.id FROM workspace_contact_invitations i JOIN workspace_invites v ON v.id = i.invite_id
            WHERE i.workspace_id = @workspaceId AND i.invitee_id = @inviteeId AND i.status = 'pending'
              AND v.cancelled_at IS NULL AND v.expires_at > now()
            """));
        if (existing is { } found)
        {
            if (tx is not null) await tx.CommitAsync(ct);
            return (InviteContactResult.Created, found);
        }
        // 한 문장 안의 CTE끼리는 서로의 변경을 못 보므로, 만료된 대기 초대 정리는 따로 먼저 실행한다(유일 인덱스).
        await conn.ExecuteAsync(Cmd("""
            UPDATE workspace_contact_invitations SET status = 'cancelled', responded_at = now()
            WHERE workspace_id = @workspaceId AND invitee_id = @inviteeId AND status = 'pending'
            """));
        var id = await conn.ExecuteScalarAsync<Guid>(Cmd("""
            WITH invite AS (
                INSERT INTO workspace_invites (workspace_id, expires_at) VALUES (@workspaceId, now() + interval '7 days')
                RETURNING id
            )
            INSERT INTO workspace_contact_invitations (workspace_id, invite_id, inviter_id, invitee_id)
            SELECT @workspaceId, id, @inviterId, @inviteeId FROM invite
            RETURNING id
            """));
        if (tx is not null) await tx.CommitAsync(ct);
        return (InviteContactResult.Created, id);
    }

    private static string ValidInvitation(string me) => $"""
        i.status = 'pending' AND i.invitee_id = {me}
        AND v.cancelled_at IS NULL AND v.expires_at > now() AND w.archived_at IS NULL
        AND NOT {Blocked(me, "i.inviter_id")}
        AND NOT EXISTS (SELECT FROM workspace_members m WHERE m.workspace_id = w.id AND m.user_id = {me})
        """;

    public async Task<IReadOnlyList<ReceivedInvitation>> InvitationsAsync(Guid userId, CancellationToken ct)
    {
        await using var conn = await source.OpenConnectionAsync(ct);
        return (await conn.QueryAsync<ReceivedInvitation>(new CommandDefinition($"""
            SELECT i.id AS invitation_id, w.id AS workspace_id, w.name AS workspace_name,
                   u.id AS inviter_id, u.display_name AS inviter_name, {Avatar} AS inviter_avatar_url,
                   i.created_at, v.expires_at
            FROM workspace_contact_invitations i
            JOIN workspace_invites v ON v.id = i.invite_id
            JOIN workspaces w ON w.id = i.workspace_id
            JOIN users u ON u.id = i.inviter_id
            WHERE {ValidInvitation("@userId")}
            ORDER BY i.created_at DESC
            """, new { userId }, cancellationToken: ct))).AsList();
    }

    public async Task<Guid?> AcceptInvitationAsync(Guid userId, Guid invitationId, CancellationToken ct)
    {
        await using var conn = await source.OpenConnectionAsync(ct);
        return await conn.ExecuteScalarAsync<Guid?>(new CommandDefinition($"""
            WITH target AS (
                SELECT i.id, i.invite_id FROM workspace_contact_invitations i
                JOIN workspace_invites v ON v.id = i.invite_id
                JOIN workspaces w ON w.id = i.workspace_id
                JOIN users me ON me.id = @userId AND me.deleted_at IS NULL
                WHERE i.id = @invitationId AND {ValidInvitation("@userId")}
                FOR UPDATE OF i
            ), requested AS (
                INSERT INTO workspace_join_requests (invite_id, user_id)
                SELECT invite_id, @userId FROM target
                ON CONFLICT (invite_id, user_id) DO UPDATE SET user_id = EXCLUDED.user_id
                RETURNING id
            ), accepted AS (
                UPDATE workspace_contact_invitations i
                SET status = 'accepted', responded_at = now(), join_request_id = (SELECT id FROM requested)
                FROM target t WHERE i.id = t.id
            )
            SELECT id FROM requested
            """, new { userId, invitationId }, cancellationToken: ct));
    }

    public async Task<bool> RejectInvitationAsync(Guid userId, Guid invitationId, CancellationToken ct)
    {
        await using var conn = await source.OpenConnectionAsync(ct);
        return await conn.ExecuteAsync(new CommandDefinition("""
            UPDATE workspace_contact_invitations SET status = 'rejected', responded_at = now()
            WHERE id = @invitationId AND invitee_id = @userId AND status = 'pending'
            """, new { userId, invitationId }, cancellationToken: ct)) == 1;
    }
}
