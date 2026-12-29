using Dapper;
using Npgsql;

namespace MainServer.Services;

public static class SqlMigrationRunner
{
    private const long MigrationAdvisoryLockKey = 8429173645120931L;

    public static async Task<IReadOnlyList<string>> ApplyAsync(
        NpgsqlDataSource dataSource,
        ILogger? logger = null,
        string? sqlDirectory = null,
        CancellationToken ct = default)
    {
        var dir = ResolveSqlDirectory(sqlDirectory);
        if (dir is null)
        {
            logger?.LogWarning("SQL migration directory not found; skipping auto-migration.");
            return [];
        }

        var files = Directory.GetFiles(dir, "*.sql")
            .OrderBy(Path.GetFileName, StringComparer.Ordinal)
            .ToArray();
        if (files.Length == 0)
            return [];

        var appliedNow = new List<string>();

        await using var conn = await dataSource.OpenConnectionAsync(ct);
        await conn.ExecuteAsync(new CommandDefinition(
            "SELECT pg_advisory_lock(@key);",
            new { key = MigrationAdvisoryLockKey },
            cancellationToken: ct));

        try
        {
            await conn.ExecuteAsync(new CommandDefinition("""
                CREATE TABLE IF NOT EXISTS schema_migrations (
                    filename text PRIMARY KEY,
                    applied_at timestamptz NOT NULL DEFAULT now()
                );
                """, cancellationToken: ct));

            var alreadyApplied = (await conn.QueryAsync<string>(new CommandDefinition(
                "SELECT filename FROM schema_migrations;",
                cancellationToken: ct))).ToHashSet(StringComparer.Ordinal);

            foreach (var file in files)
            {
                var name = Path.GetFileName(file);
                if (alreadyApplied.Contains(name))
                    continue;

                var sql = await File.ReadAllTextAsync(file, ct);
                logger?.LogInformation("Applying SQL migration: {Filename}", name);

                await using (var cmd = new NpgsqlCommand(sql, conn))
                {
                    await cmd.ExecuteNonQueryAsync(ct);
                }

                await conn.ExecuteAsync(new CommandDefinition(
                    "INSERT INTO schema_migrations (filename) VALUES (@name) ON CONFLICT DO NOTHING;",
                    new { name },
                    cancellationToken: ct));

                appliedNow.Add(name);
                logger?.LogInformation("Applied SQL migration: {Filename}", name);
            }
        }
        finally
        {
            await conn.ExecuteAsync(new CommandDefinition(
                "SELECT pg_advisory_unlock(@key);",
                new { key = MigrationAdvisoryLockKey },
                cancellationToken: CancellationToken.None));
        }

        return appliedNow;
    }

    private static string? ResolveSqlDirectory(string? explicitDirectory)
    {
        if (!string.IsNullOrWhiteSpace(explicitDirectory))
            return Directory.Exists(explicitDirectory) ? explicitDirectory : null;

        var baseDir = Path.Combine(AppContext.BaseDirectory, "Sql");
        if (Directory.Exists(baseDir))
            return baseDir;

        var cwdDir = Path.Combine(Directory.GetCurrentDirectory(), "Sql");
        return Directory.Exists(cwdDir) ? cwdDir : null;
    }
}
