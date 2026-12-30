using System.Text.Json;
using Dapper;
using MainServer.Controllers;
using MainServer.Models;
using MainServer.Repositories;
using Microsoft.AspNetCore.Mvc;
using Npgsql;
using Xunit;

namespace Jobscord.Tests;

// WBS 4.2 워크스페이스 SQL을 실제 PostgreSQL로 확인한다 (FN-002·FN-003·FN-004, 팀 결정 D-8·D-9).
// 환경 변수 JOBSCORD_TEST_PG(관리자 연결 문자열)가 있을 때만 실행하고, 없으면 아무것도 하지 않고 통과한다.
// 테스트마다 새 DB를 만들고 끝나면 지운다. 기본 테이블은 ContactRepositoryDbTests와 같은 최소 형태로 만든다.
public sealed class WorkspaceRepositoryDbTests : IAsyncLifetime
{
    private static readonly string? Admin = Environment.GetEnvironmentVariable("JOBSCORD_TEST_PG");
    private readonly string database = "workspaces_test_" + Guid.NewGuid().ToString("N");
    private NpgsqlDataSource? source;
    private WorkspaceRepository repo = null!;
    private ContactRepository contacts = null!;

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
        foreach (var file in Directory.GetFiles(SqlDir(), "*.sql").Order())
            await conn.ExecuteAsync(await File.ReadAllTextAsync(file));
        repo = new WorkspaceRepository(source);
        contacts = new ContactRepository(source);
    }

    public async Task DisposeAsync()
    {
        if (source is null) return;
        await source.DisposeAsync();
        NpgsqlConnection.ClearAllPools();
        await using var admin = NpgsqlDataSource.Create(Admin!);
        await admin.CreateCommand($"DROP DATABASE IF EXISTS {database} WITH (FORCE)").ExecuteNonQueryAsync();
    }

    private static string SqlDir()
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

    private async Task Join(Guid workspaceId, Guid userId)
    {
        await using var conn = await source!.OpenConnectionAsync();
        await conn.ExecuteAsync("INSERT INTO workspace_members (workspace_id, user_id) VALUES (@workspaceId, @userId)",
            new { workspaceId, userId });
    }

    private async Task Befriend(Guid a, string bEmail, Guid b)
    {
        await contacts.SendRequestAsync(a, bEmail, null, default);
        Assert.True(await contacts.AcceptRequestAsync(b, Assert.Single(await contacts.ReceivedAsync(b, default)).request_id, default));
    }

    private async Task<string[]> Channels(Guid workspaceId)
    {
        await using var conn = await source!.OpenConnectionAsync();
        return (await conn.QueryAsync<string>("SELECT type FROM channels WHERE workspace_id = @workspaceId ORDER BY type",
            new { workspaceId })).ToArray();
    }

    // 006의 role이 is_pm과 같은지 (PM인 사람의 id 목록을 돌려준다)
    private async Task<Guid[]> PmByRole(Guid workspaceId)
    {
        await using var conn = await source!.OpenConnectionAsync();
        Assert.Equal(0, await conn.ExecuteScalarAsync<int>(
            "SELECT count(*) FROM workspace_members WHERE workspace_id = @workspaceId AND (role = 'PM') <> is_pm", new { workspaceId }));
        return (await conn.QueryAsync<Guid>("SELECT user_id FROM workspace_members WHERE workspace_id = @workspaceId AND role = 'PM'",
            new { workspaceId })).ToArray();
    }

    // 006의 status·completed_at이 archived_at과 같은지
    private async Task<string> Status(Guid workspaceId)
    {
        await using var conn = await source!.OpenConnectionAsync();
        var (status, synced) = await conn.QuerySingleAsync<(string, bool)>("""
            SELECT status, completed_at IS NOT DISTINCT FROM archived_at FROM workspaces WHERE id = @workspaceId
            """, new { workspaceId });
        Assert.True(synced);
        return status;
    }

    private static JsonElement Json(IActionResult result) =>
        JsonSerializer.SerializeToElement(Assert.IsType<OkObjectResult>(result).Value, JsonSerializerOptions.Web);

    // FN-002·FN-004: 만든 사람이 PM, 기본 채널 2개, 고른 상호 연락처에게만 초대가 간다
    [Fact]
    public async Task CreateMakesPmChannelsAndContactInvites()
    {
        if (Admin is null) return;
        var me = await User("me@x.com", "나");
        var friend = await User("friend@x.com", "친구");
        var stranger = await User("stranger@x.com", "모르는 사람");
        await Befriend(me, "friend@x.com", friend);

        var controller = new WorkspacesController(repo, null!, null!, contacts, null!) { ControllerContext = MeControllerTests.Context(me) };
        var body = Json(await controller.Create(new("캡스톤", null, [friend, stranger, me, friend]), default));
        var id = body.GetProperty("id").GetGuid();

        Assert.Equal("pm", body.GetProperty("my_role").GetString());
        Assert.Equal(stranger, Assert.Single(body.GetProperty("failed_invite_user_ids").EnumerateArray()).GetGuid());
        Assert.Equal(["CHAT", "VOICE"], await Channels(id));
        Assert.Equal(id, Assert.Single(await contacts.InvitationsAsync(friend, default)).workspace_id);
        Assert.Empty(await contacts.InvitationsAsync(stranger, default));

        var mine = Assert.Single(await repo.GetMineAsync(me));
        Assert.Equal(("pm", "active"), (mine.MyRole, mine.Status));
        var member = Assert.Single(await repo.GetMembersAsync(id));
        Assert.True(member.IsPm);
        Assert.Equal([me], await PmByRole(id));
        Assert.Equal("ACTIVE", await Status(id));
    }

    // FN-003·D-8: PM은 1명. 위임하면 기존 PM은 일반 멤버가 되고, 두 명인 팀도 넘길 수 있다
    [Fact]
    public async Task DelegateKeepsSinglePm()
    {
        if (Admin is null) return;
        var a = await User("a@x.com", "에이");
        var b = await User("b@x.com", "비");
        var ws = await repo.CreateAsync(a, "캡스톤", null);
        await Join(ws.Id, b);

        Assert.Equal("SINGLE_PM_REQUIRED", await repo.UpdatePmsAsync(ws.Id, a, [a, b], default));
        Assert.Equal("FORBIDDEN", await repo.UpdatePmsAsync(ws.Id, b, [b], default));
        Assert.Null(await repo.UpdatePmsAsync(ws.Id, a, [b], default));

        var members = await repo.GetMembersAsync(ws.Id);
        Assert.Equal(b, Assert.Single(members, m => m.IsPm).Id);
        Assert.Equal([b], await PmByRole(ws.Id));
        Assert.Equal(("member", "pm"),
            ((await repo.GetMineAsync(a))[0].MyRole, (await repo.GetMineAsync(b))[0].MyRole));
        Assert.Equal("FORBIDDEN", await repo.UpdatePmsAsync(ws.Id, a, [a], default)); // 넘긴 뒤에는 PM이 아니다

        // DB에서도 PM 두 명은 막힌다
        await using var conn = await source!.OpenConnectionAsync();
        var error = await Assert.ThrowsAsync<PostgresException>(() => conn.ExecuteAsync(
            "UPDATE workspace_members SET is_pm = true WHERE workspace_id = @Id", new { ws.Id }));
        Assert.Equal(PostgresErrorCodes.UniqueViolation, error.SqlState);
    }

    // FN-003·D-9: 완료하면 목록에 completed로 남고 변경은 막히며, PM이 재개하면 active로 돌아온다
    [Fact]
    public async Task CompleteThenReopen()
    {
        if (Admin is null) return;
        var a = await User("a@x.com", "에이");
        var b = await User("b@x.com", "비");
        var ws = await repo.CreateAsync(a, "캡스톤", null);
        await Join(ws.Id, b);

        Assert.True(await repo.ArchiveAsync(ws.Id, "캡스톤 디자인", default));
        Assert.False(await repo.ArchiveAsync(ws.Id, "다시", default));

        Assert.Equal("COMPLETED", await Status(ws.Id));
        var done = Assert.Single(await repo.GetMineAsync(b));
        Assert.Equal(("member", "completed", "캡스톤 디자인"), (done.MyRole, done.Status, done.Category));
        Assert.Equal(new WorkspaceAccess(true, true), await repo.AccessAsync(ws.Id, a, default));
        Assert.Equal(new WorkspaceAccess(false, true), await repo.AccessAsync(ws.Id, b, default));
        Assert.False(await repo.IsPmAsync(ws.Id, a, default));
        Assert.Equal("WORKSPACE_COMPLETED", await repo.UpdatePmsAsync(ws.Id, a, [b], default));

        Assert.True(await repo.ReopenAsync(ws.Id, default));
        Assert.False(await repo.ReopenAsync(ws.Id, default));
        Assert.Equal("active", Assert.Single(await repo.GetMineAsync(b)).Status);
        Assert.Equal("ACTIVE", await Status(ws.Id));
        Assert.True(await repo.IsPmAsync(ws.Id, a, default));
    }

    // 007 마이그레이션: 예전 규칙으로 PM이 여러 명이면 만든 사람 1명만 남기고, 다시 실행해도 결과가 같다
    [Fact]
    public async Task MigrationKeepsOwnerAsOnlyPm()
    {
        if (Admin is null) return;
        var owner = await User("o@x.com", "주인");
        var other = await User("p@x.com", "피");
        await using var conn = await source!.OpenConnectionAsync();
        var id = await conn.ExecuteScalarAsync<Guid>("INSERT INTO workspaces (name, owner_id) VALUES ('옛 팀', @owner) RETURNING id", new { owner });
        await conn.ExecuteAsync("DROP INDEX workspace_members_single_pm");
        await conn.ExecuteAsync("INSERT INTO workspace_members (workspace_id, user_id, is_pm) VALUES (@id, @owner, true), (@id, @other, true)",
            new { id, owner, other });

        var migration = await File.ReadAllTextAsync(Path.Combine(SqlDir(), "007_workspace_single_pm_channels.sql"));
        await conn.ExecuteAsync(migration);
        await conn.ExecuteAsync(migration);

        Assert.Equal(owner, Assert.Single(await repo.GetMembersAsync(id), m => m.IsPm).Id);
        Assert.Equal([owner], await PmByRole(id));
        Assert.Equal(["CHAT", "VOICE"], await Channels(id));
    }
}
