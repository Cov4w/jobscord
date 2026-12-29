using Dapper;
using MainServer.Services;
using Npgsql;
using Xunit;

namespace Jobscord.Tests;

// 빈 PostgreSQL DB에서 SqlMigrationRunner가 000~006 전체 마이그레이션을 자동 적용하고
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

        var secondRun = await SqlMigrationRunner.ApplyAsync(source!, sqlDirectory: sqlDir);
        Assert.Empty(secondRun);

        await using var conn = await source!.OpenConnectionAsync();
        var tables = (await conn.QueryAsync<string>(
            "SELECT tablename FROM pg_tables WHERE schemaname = 'public';")).ToHashSet();

        // ERD v1.5.6 28개 테이블 + 운영 보조 테이블(api_mutations, workspace_invite_reissue_requests, schema_migrations)
        Assert.Contains("users", tables);
        Assert.Contains("workspaces", tables);
        Assert.Contains("workspace_members", tables);
        Assert.Contains("channels", tables);
        Assert.Contains("meetings", tables);
        Assert.Contains("meeting_utterances", tables);
        Assert.Contains("schedules", tables);
        Assert.Contains("todos", tables);
        Assert.Contains("documents", tables);
        Assert.Contains("shared_files", tables);
        Assert.Contains("schema_migrations", tables);
        Assert.True(tables.Count >= 31, $"Expected at least 31 tables, got {tables.Count}");
    }
}
