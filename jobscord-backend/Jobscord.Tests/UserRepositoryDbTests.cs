using Dapper;
using MainServer.Repositories;
using MainServer.Services;
using Npgsql;
using Xunit;

namespace Jobscord.Tests;

// FN-043 회원 탈퇴: 완료된 워크스페이스도 재개할 수 있으므로 PM을 위임해야 탈퇴할 수 있다.
// 환경 변수 JOBSCORD_TEST_PG(관리자 연결 문자열)가 있을 때만 실행하고, 없으면 아무것도 하지 않고 통과한다.
public sealed class UserRepositoryDbTests : IAsyncLifetime
{
    private static readonly string? Admin = Environment.GetEnvironmentVariable("JOBSCORD_TEST_PG");
    private readonly string database = "users_test_" + Guid.NewGuid().ToString("N");
    private NpgsqlDataSource? source;
    private WorkspaceRepository repo = null!;
    private UserRepository users = null!;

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
        users = new UserRepository(source, new NoCipher());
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

    private async Task<(bool Deleted, int Memberships)> State(Guid userId)
    {
        await using var conn = await source!.OpenConnectionAsync();
        return await conn.QuerySingleAsync<(bool, int)>("""
            SELECT deleted_at IS NOT NULL, (SELECT count(*)::int FROM workspace_members WHERE user_id = @userId)
            FROM users WHERE id = @userId
            """, new { userId });
    }

    [Fact]
    public async Task CompletedWorkspacePmMustDelegateBeforeWithdrawing()
    {
        if (Admin is null) return;
        var a = await User("a@x.com", "에이");
        var b = await User("b@x.com", "비");
        var ws = await repo.CreateAsync(a, "캡스톤", null);
        await Join(ws.Id, b);

        Assert.False(await users.DeleteAccountAsync(a, default)); // 진행 중
        Assert.True(await repo.ArchiveAsync(ws.Id, "캡스톤 디자인", default));
        Assert.False(await users.DeleteAccountAsync(a, default)); // 완료 후에도 막힌다
        Assert.Equal((false, 1), await State(a));

        // 완료된 곳은 재개한 뒤 위임한다
        Assert.True(await repo.ReopenAsync(ws.Id, default));
        Assert.Null(await repo.UpdatePmsAsync(ws.Id, a, [b], default));
        Assert.True(await repo.ArchiveAsync(ws.Id, "캡스톤 디자인", default));
        Assert.True(await users.DeleteAccountAsync(a, default));
        Assert.Equal((true, 0), await State(a));
    }

    [Fact]
    public async Task CompletedWorkspaceMemberCanWithdraw()
    {
        if (Admin is null) return;
        var a = await User("a@x.com", "에이");
        var b = await User("b@x.com", "비");
        var ws = await repo.CreateAsync(a, "캡스톤", null);
        await Join(ws.Id, b);
        Assert.True(await repo.ArchiveAsync(ws.Id, "캡스톤 디자인", default));

        Assert.True(await users.DeleteAccountAsync(b, default));
        Assert.Equal((true, 0), await State(b));
    }

    private sealed class NoCipher : ITokenCipher
    {
        public string Encrypt(string value) => value;
        public string Decrypt(string value) => value;
    }
}
