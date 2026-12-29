using Dapper;
using MainServer.Models;
using MainServer.Repositories;
using Npgsql;
using Xunit;

namespace Jobscord.Tests;

// WBS 4.4 연락처 SQL을 실제 PostgreSQL로 확인한다.
// 환경 변수 JOBSCORD_TEST_PG(관리자 연결 문자열)가 있을 때만 실행하고, 없으면 아무것도 하지 않고 통과한다.
// 예: JOBSCORD_TEST_PG="Host=127.0.0.1;Port=55432;Username=jobscord;Password=pw;Database=postgres"
// 테스트마다 새 DB를 만들고 끝나면 지운다. 기본 테이블(users·workspaces·workspace_members)은 저장소에 SQL이 없어 최소 형태로 만든다.
public sealed class ContactRepositoryDbTests : IAsyncLifetime
{
    private static readonly string? Admin = Environment.GetEnvironmentVariable("JOBSCORD_TEST_PG");
    private readonly string database = "contacts_test_" + Guid.NewGuid().ToString("N");
    private NpgsqlDataSource? source;
    private ContactRepository repo = null!;

    private const string BaseSchema = """
        CREATE TABLE users (
            id uuid PRIMARY KEY DEFAULT gen_random_uuid(),
            email text NOT NULL, google_id text NOT NULL UNIQUE, github_id bigint NOT NULL UNIQUE, github_username text NOT NULL,
            display_name text, avatar_url text, github_avatar_url text,
            created_at timestamptz NOT NULL DEFAULT now(), updated_at timestamptz NOT NULL DEFAULT now());
        CREATE TABLE workspaces (
            id uuid PRIMARY KEY DEFAULT gen_random_uuid(), name text NOT NULL, owner_id uuid NOT NULL REFERENCES users(id),
            repository_url text, created_at timestamptz NOT NULL DEFAULT now());
        CREATE TABLE workspace_members (
            workspace_id uuid NOT NULL REFERENCES workspaces(id) ON DELETE CASCADE, user_id uuid NOT NULL REFERENCES users(id),
            joined_at timestamptz NOT NULL DEFAULT now(), PRIMARY KEY (workspace_id, user_id));
        """;

    public async Task InitializeAsync()
    {
        if (Admin is null) return;
        await using (var admin = NpgsqlDataSource.Create(Admin))
            await admin.CreateCommand($"CREATE DATABASE {database}").ExecuteNonQueryAsync();
        source = NpgsqlDataSource.Create(new NpgsqlConnectionStringBuilder(Admin) { Database = database }.ConnectionString);
        await using var conn = await source.OpenConnectionAsync();
        await conn.ExecuteAsync(BaseSchema);
        var sqlDir = FindSqlDir();
        foreach (var file in Directory.GetFiles(sqlDir, "*.sql").Order())
            await conn.ExecuteAsync(await File.ReadAllTextAsync(file));
        repo = new ContactRepository(source);
    }

    public async Task DisposeAsync()
    {
        if (source is null) return;
        await source.DisposeAsync();
        NpgsqlConnection.ClearAllPools();
        await using var admin = NpgsqlDataSource.Create(Admin!);
        await admin.CreateCommand($"DROP DATABASE IF EXISTS {database} WITH (FORCE)").ExecuteNonQueryAsync();
    }

    private static string FindSqlDir()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
        {
            var candidate = Path.Combine(dir.FullName, "MainServer", "Sql");
            if (Directory.Exists(candidate)) return candidate;
        }
        throw new DirectoryNotFoundException("MainServer/Sql");
    }

    private static int seq;
    private async Task<Guid> User(string email, string name)
    {
        var n = Interlocked.Increment(ref seq);
        await using var conn = await source!.OpenConnectionAsync();
        return await conn.ExecuteScalarAsync<Guid>("""
            INSERT INTO users (email, google_id, github_id, github_username, display_name)
            VALUES (@email, @g, @n, @u, @name) RETURNING id
            """, new { email, name, n, g = "g" + n, u = "u" + n });
    }

    private async Task<Guid> Workspace(Guid pm)
    {
        await using var conn = await source!.OpenConnectionAsync();
        var id = await conn.ExecuteScalarAsync<Guid>("INSERT INTO workspaces (name, owner_id) VALUES ('캡스톤', @pm) RETURNING id", new { pm });
        await conn.ExecuteAsync("INSERT INTO workspace_members (workspace_id, user_id, is_pm) VALUES (@id, @pm, true)", new { id, pm });
        return id;
    }

    private async Task Befriend(Guid a, string bEmail, Guid b)
    {
        await repo.SendRequestAsync(a, bEmail, null, default);
        Assert.True(await repo.AcceptRequestAsync(b, Assert.Single(await repo.ReceivedAsync(b, default)).request_id, default));
    }

    [Fact]
    public async Task RequestAcceptMakesMutualContacts()
    {
        if (Admin is null) return;
        var a = await User("a@x.com", "에이");
        var b = await User("B@x.com", "비");

        await repo.SendRequestAsync(a, "b@X.com", "안녕하세요", default);
        await repo.SendRequestAsync(a, "b@x.com", "다시", default); // 같은 사람에게 다시 보내면 한 건으로 갱신

        var received = Assert.Single(await repo.ReceivedAsync(b, default));
        Assert.Equal(a, received.user_id);
        Assert.Equal("다시", received.message);
        Assert.Empty(await repo.ReceivedAsync(a, default));
        Assert.Equal("pending", Assert.Single(await repo.SentAsync(a, default)).status);

        Assert.False(await repo.AcceptRequestAsync(a, received.request_id, default)); // 보낸 사람은 수락 못 함
        Assert.True(await repo.AcceptRequestAsync(b, received.request_id, default));
        Assert.False(await repo.AcceptRequestAsync(b, received.request_id, default)); // 두 번은 안 됨

        Assert.Equal(b, Assert.Single(await repo.ContactsAsync(a, default)).user_id);
        Assert.Equal(a, Assert.Single(await repo.ContactsAsync(b, default)).user_id);
        Assert.Equal("accepted", Assert.Single(await repo.SentAsync(a, default)).status);

        await repo.RemoveContactAsync(b, a, default);
        Assert.Empty(await repo.ContactsAsync(a, default));
        Assert.Empty(await repo.ContactsAsync(b, default));
    }

    [Fact]
    public async Task UnknownEmailAndSelfLookTheSameToSender()
    {
        if (Admin is null) return;
        var a = await User("a@x.com", "에이");

        await repo.SendRequestAsync(a, "nobody@x.com", null, default); // 없는 사람: 오류 없이 보낸 목록에만 남음
        await repo.SendRequestAsync(a, "A@x.com", null, default);      // 자기 자신: 기록 안 함

        Assert.Equal("nobody@x.com", Assert.Single(await repo.SentAsync(a, default)).email);

        // FN-005: 가입 회원에게만 발송하므로, 나중에 그 이메일로 가입해도 전달되지 않는다
        var later = await User("nobody@x.com", "나중");
        Assert.Empty(await repo.ReceivedAsync(later, default));

        // 가입한 뒤 다시 보내면 그때 발송된다(같은 요청 한 건으로 갱신)
        await repo.SendRequestAsync(a, "nobody@x.com", "다시", default);
        Assert.Equal("다시", Assert.Single(await repo.ReceivedAsync(later, default)).message);
        Assert.Single(await repo.SentAsync(a, default));
    }

    [Fact]
    public async Task CrossRequestsBecomeContactsAtOnce()
    {
        if (Admin is null) return;
        var a = await User("a@x.com", "에이");
        var b = await User("b@x.com", "비");

        await repo.SendRequestAsync(a, "b@x.com", null, default);
        await repo.SendRequestAsync(b, "a@x.com", null, default); // 서로 보내면 바로 연락처

        Assert.Single(await repo.ContactsAsync(a, default));
        Assert.Empty(await repo.ReceivedAsync(a, default));
        Assert.Empty(await repo.ReceivedAsync(b, default));
    }

    // 실제 API 요청은 [Mutation]의 TransactionScope 안에서 실행된다.
    [Fact]
    public async Task WorksInsideMutationTransactionScope()
    {
        if (Admin is null) return;
        var a = await User("a@x.com", "에이");
        var b = await User("b@x.com", "비");
        var ws = await Workspace(a);
        await repo.SendRequestAsync(a, "b@x.com", null, default);

        using (var scope = new System.Transactions.TransactionScope(System.Transactions.TransactionScopeAsyncFlowOption.Enabled))
        {
            await repo.SendRequestAsync(b, "a@x.com", null, default); // 교차 요청 → 수락 경로
            Assert.Equal(InviteContactResult.Created, (await repo.InviteAsync(ws, a, b, default)).Result);
            scope.Complete();
        }
        Assert.Single(await repo.ContactsAsync(a, default));
        Assert.Single(await repo.InvitationsAsync(b, default));

        using (new System.Transactions.TransactionScope(System.Transactions.TransactionScopeAsyncFlowOption.Enabled))
            await repo.BlockAsync(a, b, default); // Complete 안 함 → 되돌려짐
        Assert.False(await repo.IsBlockedAsync(a, b, default));
    }

    [Fact]
    public async Task RejectHidesRequest()
    {
        if (Admin is null) return;
        var a = await User("a@x.com", "에이");
        var b = await User("b@x.com", "비");
        await repo.SendRequestAsync(a, "b@x.com", null, default);
        var id = Assert.Single(await repo.ReceivedAsync(b, default)).request_id;

        Assert.True(await repo.RejectRequestAsync(b, id, default));
        Assert.Empty(await repo.ReceivedAsync(b, default));
        Assert.False(await repo.AcceptRequestAsync(b, id, default));
        Assert.Empty(await repo.ContactsAsync(a, default));
    }

    [Fact]
    public async Task BlockRemovesContactAndHidesEverythingWithoutTellingTheOtherSide()
    {
        if (Admin is null) return;
        var a = await User("a@x.com", "에이");
        var b = await User("b@x.com", "비");
        await Befriend(a, "b@x.com", b);

        Assert.True(await repo.BlockAsync(b, a, default));
        Assert.True(await repo.IsBlockedAsync(b, a, default));
        Assert.False(await repo.IsBlockedAsync(a, b, default));
        Assert.Equal(a, Assert.Single(await repo.BlocksAsync(b, default)).user_id);
        Assert.Empty(await repo.ContactsAsync(a, default));
        Assert.Empty(await repo.ContactsAsync(b, default));

        // FN-005: 차단 관계면 발송하지 않는다. 보낸 사람에게는 그냥 대기 중으로 보인다
        await repo.SendRequestAsync(a, "b@x.com", null, default);
        Assert.Empty(await repo.ReceivedAsync(b, default));
        Assert.Contains(await repo.SentAsync(a, default), r => r.status == "pending");

        Assert.False(await repo.BlockAsync(b, Guid.NewGuid(), default)); // 없는 사용자

        await repo.UnblockAsync(b, a, default);
        Assert.False(await repo.IsBlockedAsync(b, a, default));
        Assert.Empty(await repo.ReceivedAsync(b, default)); // FN-007: 차단만 풀린다. 막혔던 요청은 전달되지 않는다
    }

    [Fact]
    public async Task InvitationGoesThroughPmApproval()
    {
        if (Admin is null) return;
        var pm = await User("pm@x.com", "피엠");
        var friend = await User("f@x.com", "친구");
        var stranger = await User("s@x.com", "남");
        var ws = await Workspace(pm);
        await Befriend(pm, "f@x.com", friend);

        Assert.Equal(InviteContactResult.NotContact, (await repo.InviteAsync(ws, pm, stranger, default)).Result);
        var (result, invitationId) = await repo.InviteAsync(ws, pm, friend, default);
        Assert.Equal(InviteContactResult.Created, result);
        Assert.Equal(invitationId, (await repo.InviteAsync(ws, pm, friend, default)).InvitationId); // 다시 보내도 같은 초대

        var invitation = Assert.Single(await repo.InvitationsAsync(friend, default));
        Assert.Equal("캡스톤", invitation.workspace_name);
        Assert.Equal(pm, invitation.inviter_id);
        Assert.Empty(await repo.InvitationsAsync(stranger, default));

        Assert.Null(await repo.AcceptInvitationAsync(stranger, invitationId, default)); // 남의 초대는 수락 못 함
        var requestId = await repo.AcceptInvitationAsync(friend, invitationId, default);
        Assert.NotNull(requestId);
        Assert.Null(await repo.AcceptInvitationAsync(friend, invitationId, default));
        Assert.Empty(await repo.InvitationsAsync(friend, default));

        // 기존 PM 가입 요청 목록과 승인 흐름에 그대로 들어간다
        var pending = Assert.Single(await new JoinRequestRepository(source!).ListAsync(ws, false, default));
        Assert.Equal(requestId, pending.request_id);
        Assert.Equal(friend, pending.user_id);

        await using var conn = await source!.OpenConnectionAsync();
        await conn.ExecuteAsync("INSERT INTO workspace_members (workspace_id, user_id) VALUES (@ws, @friend)", new { ws, friend });
        Assert.Equal(InviteContactResult.AlreadyMember, (await repo.InviteAsync(ws, pm, friend, default)).Result);
    }

    [Fact]
    public async Task RejectedOrExpiredInvitationsDisappear()
    {
        if (Admin is null) return;
        var pm = await User("pm@x.com", "피엠");
        var friend = await User("f@x.com", "친구");
        var ws = await Workspace(pm);
        await Befriend(pm, "f@x.com", friend);

        var first = (await repo.InviteAsync(ws, pm, friend, default)).InvitationId;
        Assert.True(await repo.RejectInvitationAsync(friend, first, default));
        Assert.Empty(await repo.InvitationsAsync(friend, default));

        var second = (await repo.InviteAsync(ws, pm, friend, default)).InvitationId;
        Assert.NotEqual(first, second);
        await using (var conn = await source!.OpenConnectionAsync())
            await conn.ExecuteAsync("""
                UPDATE workspace_invites SET expires_at = now() - interval '1 minute'
                WHERE id = (SELECT invite_id FROM workspace_contact_invitations WHERE id = @second)
                """, new { second });
        Assert.Empty(await repo.InvitationsAsync(friend, default));
        Assert.Null(await repo.AcceptInvitationAsync(friend, second, default));

        var third = (await repo.InviteAsync(ws, pm, friend, default)).InvitationId; // 만료됐으면 새로 보냄
        Assert.NotEqual(second, third);
        Assert.Single(await repo.InvitationsAsync(friend, default));

        // 차단하면 초대도 보이지 않는다
        await repo.BlockAsync(friend, pm, default);
        Assert.Empty(await repo.InvitationsAsync(friend, default));
    }
}
