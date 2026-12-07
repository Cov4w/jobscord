using Dapper;
using MainServer.Models;
using Npgsql;

namespace MainServer.Repositories;

public sealed class UserRepository(NpgsqlDataSource dataSource) : IUserRepository
{
    // GitHub 로그인 시 호출: 처음이면 가입, 이미 있으면 프로필 갱신 → jobscord 사용자 Id(Guid) 반환
    public async Task<Guid> UpsertGitHubUserAsync(
        long gitHubId,
        string gitHubUsername,
        string? name,
        string? avatarUrl,
        CancellationToken ct = default)
    {
        await using var conn = await dataSource.OpenConnectionAsync(ct);
        const string sql = """
            INSERT INTO users (
                github_id,
                github_username,
                display_name,
                github_avatar_url
            )
            VALUES (
                @GitHubId,
                @GitHubUsername,
                @Name,
                @AvatarUrl
            )
            ON CONFLICT (github_id) DO UPDATE
               SET github_username = EXCLUDED.github_username,
                   display_name = EXCLUDED.display_name,
                   github_avatar_url = EXCLUDED.github_avatar_url,
                   updated_at = now()
            RETURNING id;
            """;

        var cmd = new CommandDefinition(
            sql,
            new { GitHubId = gitHubId, GitHubUsername = gitHubUsername, Name = name, AvatarUrl = avatarUrl },
            cancellationToken: ct);

        return await conn.ExecuteScalarAsync<Guid>(cmd);
    }

    public async Task<UserDto?> GetAsync(Guid id, CancellationToken ct = default)
    {
        await using var conn = await dataSource.OpenConnectionAsync(ct);
        const string sql = """
            SELECT id AS Id, github_username AS Login, display_name AS Name, github_avatar_url AS AvatarUrl
            FROM users
            WHERE id = @Id;
            """;

        var cmd = new CommandDefinition(sql, new { Id = id }, cancellationToken: ct);
        return await conn.QuerySingleOrDefaultAsync<UserDto>(cmd);
    }

    public async Task<IReadOnlyList<UserDto>> GetAllAsync(CancellationToken ct = default)
    {
        await using var conn = await dataSource.OpenConnectionAsync(ct);
        const string sql = """
            SELECT id AS Id, github_username AS Login, display_name AS Name, github_avatar_url AS AvatarUrl
            FROM users
            ORDER BY github_username;
            """;

        var cmd = new CommandDefinition(sql, cancellationToken: ct);
        return (await conn.QueryAsync<UserDto>(cmd)).AsList();
    }
}
