using Dapper;
using MainServer.Services;
using Npgsql;
using Xunit;

namespace Jobscord.Tests;

// 빈 PostgreSQL DB에서 SqlMigrationRunner가 000~008 전체 마이그레이션을 자동 적용하고
// 재실행 시 이미 적용된 파일을 건너뛰는지(멱등성) 실제 DB로 검증한다.
// 환경 변수 JOBSCORD_TEST_PG가 없으면 건너뛴다.
public sealed class SqlMigrationRunnerDbTests : IAsyncLifetime
{
    private static readonly string? Admin = Environment.GetEnvironmentVariable("JOBSCORD_TEST_PG");
    private readonly string database = "migration_test_" + Guid.NewGuid().ToString("N");
    private NpgsqlDataSource? source;

    public async Task InitializeAsync()
    {
        if (Admin is null) return;
        await using (var admin = NpgsqlDataSource.Create(Admin))
            await admin.CreateCommand($"CREATE DATABASE {database}").ExecuteNonQueryAsync();
        source = NpgsqlDataSource.Create(new NpgsqlConnectionStringBuilder(Admin) { Database = database }.ConnectionString);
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

    [Fact]
    public async Task AppliesAllMigrationsFromBlankDatabaseAndSkipsOnRerun()
    {
        if (Admin is null) return;

        var sqlDir = FindSqlDir();
        var expectedCount = Directory.GetFiles(sqlDir, "*.sql").Length;

        var firstRun = await SqlMigrationRunner.ApplyAsync(source!, sqlDirectory: sqlDir);
        Assert.Equal(expectedCount, firstRun.Count);
        Assert.Contains("000_base_schema.sql", firstRun);
        Assert.Contains("006_erd_v1_5_6_tables.sql", firstRun);
        Assert.Contains("008_drop_unused_duplicate_columns.sql", firstRun);
        Assert.Contains("009_v1_6_0_schema.sql", firstRun);
        Assert.Contains("010_cleanup_and_9_decisions.sql", firstRun);

        var secondRun = await SqlMigrationRunner.ApplyAsync(source!, sqlDirectory: sqlDir);
        Assert.Empty(secondRun);

        await using var conn = await source!.OpenConnectionAsync();
        var tables = (await conn.QueryAsync<string>(
            "SELECT tablename FROM pg_tables WHERE schemaname = 'public';")).ToHashSet();

        // ERD v1.6.0 핵심 27개 + 보조 3개(api_mutations, workspace_invite_reissue_requests, ml_gold_labels) + schema_migrations = 31개
        Assert.Contains("users", tables);
        Assert.Contains("workspaces", tables);
        Assert.Contains("workspace_members", tables);
        Assert.Contains("channels", tables);
        Assert.Contains("meetings", tables);
        Assert.Contains("meeting_utterances", tables);
        Assert.Contains("meeting_guest_invites", tables);
        Assert.Contains("approval_card_consents", tables);
        Assert.Contains("notifications", tables);
        Assert.Contains("user_notification_settings", tables);
        Assert.Contains("ml_gold_labels", tables);
        Assert.Contains("schedules", tables);
        Assert.Contains("todos", tables);
        Assert.Contains("documents", tables);
        Assert.Contains("shared_files", tables);
        Assert.Contains("schema_migrations", tables);
        Assert.DoesNotContain("contact_requests", tables);
        Assert.DoesNotContain("contacts", tables);
        Assert.DoesNotContain("user_blocks", tables);
        Assert.DoesNotContain("workspace_contact_invitations", tables);
        Assert.DoesNotContain("portfolios", tables);
        Assert.True(tables.Count >= 31, $"Expected at least 31 tables, got {tables.Count}");

        var columns = (await conn.QueryAsync<string>("""
            SELECT table_name || '.' || column_name
            FROM information_schema.columns
            WHERE table_schema = 'public';
            """)).ToHashSet();

        string[] removed = [
            "users.preferred_lang", "users.status", "users.bio", "users.skills",
            "workspace_invites.status",
            "workspace_join_requests.invitation_id", "workspace_join_requests.status", "workspace_join_requests.decided_at",
            "approval_cards.card_type", "approval_cards.payload", "approval_cards.source_message_id", "approval_cards.source_meeting_id",
            "external_sync_jobs.provider", "external_sync_jobs.action",
            "documents.google_docs_url", "ai_queries.channel_id"
        ];
        string[] retained = [
            "users.language", "users.deleted_at",
            "workspace_invites.cancelled_at", "workspace_invites.expires_at", "workspace_invites.used_at",
            "workspace_join_requests.invite_id", "workspace_join_requests.approved_at", "workspace_join_requests.rejected_at",
            "approval_cards.action_type", "approval_cards.form_json", "approval_cards.source_ids",
            "approval_cards.status", "approval_cards.execution_status", "external_sync_jobs.tool_name", "external_sync_jobs.status",
            "workspace_members.is_pm", "workspace_members.role", "workspaces.archived_at", "workspaces.status",
            "workspaces.completed_at",
            "shared_files.deleted_at", "workspace_messages.file_id", "meeting_utterances.source_version",
            "approval_cards.proposer_id", "approval_cards.consent_round",
            "meeting_guest_invites.token_hash", "notifications.dedup_key",
            "user_notification_settings.approval_consent", "approval_card_consents.decision",
            "ml_gold_labels.user_decision", "documents.content_format"
        ];
        Assert.All(removed, column => Assert.DoesNotContain(column, columns));
        Assert.All(retained, column => Assert.Contains(column, columns));
    }
}
