using MainServer.Services;
using Dapper;
using MainServer.Models;
using Npgsql;

namespace MainServer.Repositories;

public sealed class UserRepository(NpgsqlDataSource dataSource, ITokenCipher cipher) : IUserRepository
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
            new { GitHubId = gitHubId, GitHubUsername = gitHubUsername, Name = name, AvatarUrl = avatarUrl, AccessToken = accessToken is null ? null : cipher.Encrypt(accessToken) },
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
             WHERE id = @UserId AND deleted_at IS NULL;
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
                new { UserId = userId, GitHubId = gitHubId, GitHubUsername = gitHubUsername, AvatarUrl = avatarUrl, AccessToken = accessToken is null ? null : cipher.Encrypt(accessToken) },
                tx,
                cancellationToken: ct));

            if (affected == 0) return false;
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
            WHERE id = @UserId AND deleted_at IS NULL;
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
            WHERE id = @UserId AND deleted_at IS NULL;
            """;

        var token = await conn.ExecuteScalarAsync<string?>(
            new CommandDefinition(sql, new { UserId = userId }, cancellationToken: ct));
        return token is null ? null : cipher.Decrypt(token);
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
            WHERE id = @Id AND deleted_at IS NULL;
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
            WHERE deleted_at IS NULL
            ORDER BY COALESCE(email, github_username, google_id, '');
            """;

        var cmd = new CommandDefinition(sql, cancellationToken: ct);
        return (await conn.QueryAsync<UserDto>(cmd)).AsList();
    }

    // DM·발신자 표시 대상: Google 계정 + 본인 또는 같은 워크스페이스 멤버만 노출
    // shortcut: workspace co-members only until WBS 4.4 contacts table is added
    public async Task<IReadOnlyList<UserDto>> GetVisibleAsync(Guid currentUserId, CancellationToken ct = default)
    {
        await using var conn = await dataSource.OpenConnectionAsync(ct);
        const string sql = """
            SELECT u.id AS Id,
                   COALESCE(u.email, u.google_id, '') AS Login,
                   u.display_name AS Name,
                   COALESCE(u.avatar_url, u.github_avatar_url) AS AvatarUrl
            FROM users u
            WHERE (
                  u.deleted_at IS NULL
                  AND u.google_id IS NOT NULL
                  AND (
                      u.id = @CurrentUserId
                      OR EXISTS (
                          SELECT 1
                          FROM workspace_members m1
                          JOIN workspace_members m2 ON m1.workspace_id = m2.workspace_id
                          WHERE m1.user_id = @CurrentUserId
                            AND m2.user_id = u.id
                      )
                  )
              )
              -- FN-008: 팀을 나갔거나 탈퇴한 상대와의 기존 1:1 대화도 읽을 수 있어야 한다
              OR EXISTS (SELECT 1 FROM direct_messages d WHERE d.sender_id = @CurrentUserId AND d.receiver_id = u.id)
              OR EXISTS (SELECT 1 FROM direct_messages d WHERE d.sender_id = u.id AND d.receiver_id = @CurrentUserId)
            ORDER BY COALESCE(u.email, u.google_id, '');
            """;

        var cmd = new CommandDefinition(sql, new { CurrentUserId = currentUserId }, cancellationToken: ct);
        return (await conn.QueryAsync<UserDto>(cmd)).AsList();
    }

    public async Task<UserSettings?> SettingsAsync(Guid userId, SettingsPatch? patch, CancellationToken ct)
    {
        await using var conn = await dataSource.OpenConnectionAsync(ct);
        const string fields = "language, llm, google_vault_token IS NOT NULL, github_access_token IS NOT NULL";
        const string where = " WHERE id = @userId AND deleted_at IS NULL";
        var sql = patch is null ? "SELECT " + fields + " FROM users" + where :
            "UPDATE users SET language = COALESCE(@language, language), llm = COALESCE(@llm, llm)" + where + " RETURNING " + fields;
        var row = await conn.QuerySingleOrDefaultAsync<(string Language, string Llm, bool Google, bool GitHub)>(
            new CommandDefinition(sql, new { userId, language = patch?.Language, llm = patch?.Llm }, cancellationToken: ct));
        return row.Language is null ? null : new(row.Language, row.Llm,
            [new("google", row.Google), new("github", row.GitHub)]);
    }

    public async Task<bool> RevokeVaultAsync(Guid userId, string provider, CancellationToken ct)
    {
        await using var conn = await dataSource.OpenConnectionAsync(ct);
        // Vault revocation leaves login identities intact.
        // Google 금고(캘린더·문서)는 로그인 계정과 별개라서 누구나 끊을 수 있다.
        var sql = provider switch
        {
            "github" => "UPDATE users SET github_access_token = NULL, updated_at = now() WHERE id = @userId AND deleted_at IS NULL",
            "google" => "UPDATE users SET google_vault_token = NULL, updated_at = now() WHERE id = @userId AND deleted_at IS NULL",
            _ => throw new ArgumentOutOfRangeException(nameof(provider))
        };
        return await conn.ExecuteAsync(new CommandDefinition(sql, new { userId }, cancellationToken: ct)) == 1;
    }

    public async Task<bool> SaveGoogleVaultTokenAsync(Guid userId, string refreshToken, CancellationToken ct)
    {
        await using var conn = await dataSource.OpenConnectionAsync(ct);
        const string sql = """
            UPDATE users SET google_vault_token = @Token, updated_at = now()
            WHERE id = @UserId AND deleted_at IS NULL;
            """;
        return await conn.ExecuteAsync(new CommandDefinition(sql,
            new { UserId = userId, Token = cipher.Encrypt(refreshToken) }, cancellationToken: ct)) == 1;
    }

    public async Task<string?> GetGoogleVaultTokenAsync(Guid userId, CancellationToken ct)
    {
        await using var conn = await dataSource.OpenConnectionAsync(ct);
        const string sql = "SELECT google_vault_token FROM users WHERE id = @UserId AND deleted_at IS NULL;";
        var token = await conn.ExecuteScalarAsync<string?>(new CommandDefinition(sql, new { UserId = userId }, cancellationToken: ct));
        return token is null ? null : cipher.Decrypt(token);
    }

    public async Task<bool> DeleteAccountAsync(Guid userId, CancellationToken ct)
    {
        await using var conn = await dataSource.OpenConnectionAsync(ct);
        await using var tx = await conn.BeginTransactionAsync(ct);
        CommandDefinition Command(string sql) => new(sql, new { userId }, tx, cancellationToken: ct);
        await conn.ExecuteAsync(Command("SELECT id FROM users WHERE id = @userId FOR UPDATE"));
        await conn.ExecuteAsync(Command("""
            SELECT w.id FROM workspaces w JOIN workspace_members m ON m.workspace_id = w.id
            WHERE m.user_id = @userId ORDER BY w.id FOR UPDATE OF w
            """));
        // 완료된 워크스페이스도 PM이 재개할 수 있으므로 함께 검사한다 (FN-043).
        if (await conn.ExecuteScalarAsync<bool>(Command("""
            SELECT EXISTS (
                SELECT FROM workspace_members m
                WHERE m.user_id = @userId AND m.is_pm
                  AND NOT EXISTS (SELECT FROM workspace_members p
                      WHERE p.workspace_id = m.workspace_id AND p.is_pm AND p.user_id <> @userId))
            """))) return false;

        await conn.ExecuteAsync(Command("""
            DELETE FROM workspace_members WHERE user_id = @userId;
            DELETE FROM api_mutations WHERE user_id = @userId;
            UPDATE users SET email = NULL, google_id = NULL, github_id = NULL, github_username = NULL,
                display_name = '탈퇴한 사용자', avatar_url = NULL, github_avatar_url = NULL,
                github_access_token = NULL, google_vault_token = NULL, deleted_at = now(), updated_at = now()
            WHERE id = @userId AND deleted_at IS NULL;
            """));
        await tx.CommitAsync(ct);
        return true;
    }
}
