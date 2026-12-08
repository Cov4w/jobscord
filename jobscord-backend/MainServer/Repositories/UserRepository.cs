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
        string? accessToken = null,
        CancellationToken ct = default)
    {
        await using var conn = await dataSource.OpenConnectionAsync(ct);
        const string sql = """
            INSERT INTO users (
                github_id,
                github_username,
                display_name,
                github_avatar_url,
                github_access_token
            )
            VALUES (
                @GitHubId,
                @GitHubUsername,
                @Name,
                @AvatarUrl,
                @AccessToken
            )
            ON CONFLICT (github_id) DO UPDATE
               SET github_username = EXCLUDED.github_username,
                   display_name = EXCLUDED.display_name,
                   github_avatar_url = EXCLUDED.github_avatar_url,
                   github_access_token = COALESCE(EXCLUDED.github_access_token, users.github_access_token),
                   updated_at = now()
            RETURNING id;
            """;

        var cmd = new CommandDefinition(
            sql,
            new { GitHubId = gitHubId, GitHubUsername = gitHubUsername, Name = name, AvatarUrl = avatarUrl, AccessToken = accessToken },
            cancellationToken: ct);

        return await conn.ExecuteScalarAsync<Guid>(cmd);
    }

    // Google 로그인 시 호출: 처음이면 가입, 이미 있으면 프로필 갱신 → jobscord 사용자 Id(Guid) 반환
    public async Task<Guid> UpsertGoogleUserAsync(
        string googleId,
        string email,
        string? name,
        string? avatarUrl,
        CancellationToken ct = default)
    {
        await using var conn = await dataSource.OpenConnectionAsync(ct);
        const string sql = """
            INSERT INTO users (
                google_id,
                email,
                display_name,
                avatar_url
            )
            VALUES (
                @GoogleId,
                @Email,
                @Name,
                @AvatarUrl
            )
            ON CONFLICT (google_id) WHERE google_id IS NOT NULL DO UPDATE
               SET email = EXCLUDED.email,
                   display_name = EXCLUDED.display_name,
                   avatar_url = EXCLUDED.avatar_url,
                   updated_at = now()
            RETURNING id;
            """;

        var cmd = new CommandDefinition(
            sql,
            new { GoogleId = googleId, Email = email, Name = name, AvatarUrl = avatarUrl },
            cancellationToken: ct);

        return await conn.ExecuteScalarAsync<Guid>(cmd);
    }

    // 기존 사용자 계정에 GitHub 계정 연동
    // - 예전 GitHub 단독 계정(google_id IS NULL)에 묶여 있던 github_id라면 현재 계정으로 이전
    // - 이미 다른 Google 계정에 연동된 github_id면 false 반환
    public async Task<bool> LinkGitHubAsync(
        Guid userId,
        long gitHubId,
        string gitHubUsername,
        string? avatarUrl,
        string? accessToken,
        CancellationToken ct = default)
    {
        await using var conn = await dataSource.OpenConnectionAsync(ct);
        await using var tx = await conn.BeginTransactionAsync(ct);

        const string detachLegacySql = """
            UPDATE users
               SET github_id = NULL,
                   github_username = NULL,
                   github_avatar_url = NULL,
                   github_access_token = NULL,
                   updated_at = now()
             WHERE github_id = @GitHubId
               AND id <> @UserId
               AND google_id IS NULL;
            """;

        const string linkSql = """
            UPDATE users
               SET github_id = @GitHubId,
                   github_username = @GitHubUsername,
                   github_avatar_url = @AvatarUrl,
                   github_access_token = @AccessToken,
                   updated_at = now()
             WHERE id = @UserId;
            """;

        try
        {
            await conn.ExecuteAsync(new CommandDefinition(
                detachLegacySql,
                new { UserId = userId, GitHubId = gitHubId },
                tx,
                cancellationToken: ct));

            var affected = await conn.ExecuteAsync(new CommandDefinition(
                linkSql,
                new { UserId = userId, GitHubId = gitHubId, GitHubUsername = gitHubUsername, AvatarUrl = avatarUrl, AccessToken = accessToken },
                tx,
                cancellationToken: ct));

            await tx.CommitAsync(ct);
            return affected > 0;
        }
        catch (PostgresException ex) when (ex.SqlState == PostgresErrorCodes.UniqueViolation)
        {
            await tx.RollbackAsync(ct);
            return false;
        }
    }

    // GitHub 연동 해제 (Google 계정이 연결된 사용자만 해제 가능)
    public async Task<bool> UnlinkGitHubAsync(Guid userId, CancellationToken ct = default)
    {
        await using var conn = await dataSource.OpenConnectionAsync(ct);
        const string sql = """
            UPDATE users
               SET github_id = NULL,
                   github_username = NULL,
                   github_avatar_url = NULL,
                   github_access_token = NULL,
                   updated_at = now()
             WHERE id = @UserId
               AND google_id IS NOT NULL;
            """;

        var affected = await conn.ExecuteAsync(new CommandDefinition(sql, new { UserId = userId }, cancellationToken: ct));
        return affected > 0;
    }

    public async Task<GitHubLinkStatus> GetGitHubLinkAsync(Guid userId, CancellationToken ct = default)
    {
        await using var conn = await dataSource.OpenConnectionAsync(ct);
        const string sql = """
            SELECT (github_id IS NOT NULL) AS Connected,
                   github_username AS Username,
                   github_avatar_url AS AvatarUrl
            FROM users
            WHERE id = @UserId;
            """;

        var result = await conn.QuerySingleOrDefaultAsync<GitHubLinkStatus>(
            new CommandDefinition(sql, new { UserId = userId }, cancellationToken: ct));
        return result ?? new GitHubLinkStatus(false, null, null);
    }

    public async Task<string?> GetGitHubAccessTokenAsync(Guid userId, CancellationToken ct = default)
    {
        await using var conn = await dataSource.OpenConnectionAsync(ct);
        const string sql = """
            SELECT github_access_token
            FROM users
            WHERE id = @UserId;
            """;

        return await conn.ExecuteScalarAsync<string?>(
            new CommandDefinition(sql, new { UserId = userId }, cancellationToken: ct));
    }

    public async Task<UserDto?> GetAsync(Guid id, CancellationToken ct = default)
    {
        await using var conn = await dataSource.OpenConnectionAsync(ct);
        const string sql = """
            SELECT id AS Id,
                   COALESCE(email, github_username, google_id, '') AS Login,
                   display_name AS Name,
                   COALESCE(avatar_url, github_avatar_url) AS AvatarUrl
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
            SELECT id AS Id,
                   COALESCE(email, github_username, google_id, '') AS Login,
                   display_name AS Name,
                   COALESCE(avatar_url, github_avatar_url) AS AvatarUrl
            FROM users
            ORDER BY COALESCE(email, github_username, google_id, '');
            """;

        var cmd = new CommandDefinition(sql, cancellationToken: ct);
        return (await conn.QueryAsync<UserDto>(cmd)).AsList();
    }
}
