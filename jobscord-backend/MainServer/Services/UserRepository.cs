using Dapper;
using MainServer.Models;
using Npgsql;

namespace MainServer.Services;

public class UserRepository(IConfiguration config)
{
    private readonly string _connStr = config.GetConnectionString("DefaultConnection")!;

    // GitHub 로그인 시 호출: 처음이면 가입, 이미 있으면 프로필 갱신 → jobscord 사용자 Id(Guid) 반환
    public async Task<Guid> UpsertGitHubUserAsync(long gitHubId, string login, string? name, string? avatarUrl)
    {
        await using var conn = new NpgsqlConnection(_connStr);
        const string sql = """
            INSERT INTO users (github_id, login, name, avatar_url)
            VALUES (@GitHubId, @Login, @Name, @AvatarUrl)
            ON CONFLICT (github_id) DO UPDATE
               SET login = EXCLUDED.login,
                   name = EXCLUDED.name,
                   avatar_url = EXCLUDED.avatar_url,
                   last_login_at = now()
            RETURNING id;
            """;
        return await conn.ExecuteScalarAsync<Guid>(sql, new { GitHubId = gitHubId, Login = login, Name = name, AvatarUrl = avatarUrl });
    }

    public async Task<UserDto?> GetAsync(Guid id)
    {
        await using var conn = new NpgsqlConnection(_connStr);
        return await conn.QuerySingleOrDefaultAsync<UserDto>(
            "SELECT id AS Id, login AS Login, name AS Name, avatar_url AS AvatarUrl FROM users WHERE id = @Id;",
            new { Id = id });
    }

    public async Task<IEnumerable<UserDto>> GetAllAsync()
    {
        await using var conn = new NpgsqlConnection(_connStr);
        return await conn.QueryAsync<UserDto>(
            "SELECT id AS Id, login AS Login, name AS Name, avatar_url AS AvatarUrl FROM users ORDER BY login;");
    }
}
