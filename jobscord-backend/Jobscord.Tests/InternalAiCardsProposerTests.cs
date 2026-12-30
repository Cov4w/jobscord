using System.Text.Json;
using Dapper;
using MainServer.Controllers;
using MainServer.Services;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using Npgsql;
using Xunit;

namespace Jobscord.Tests;

public sealed class InternalAiCardsProposerTests : IAsyncLifetime
{
    private static readonly string? Admin = Environment.GetEnvironmentVariable("JOBSCORD_TEST_PG");
    private readonly string database = "proposer_test_" + Guid.NewGuid().ToString("N");
    private readonly Guid workspace = Guid.NewGuid(), pm = Guid.NewGuid(), starter = Guid.NewGuid();
    private readonly Guid member = Guid.NewGuid(), meeting = Guid.NewGuid(), utterance = Guid.NewGuid();
    private NpgsqlDataSource? source;
    private InternalAiCardsController controller = null!;

    public async Task InitializeAsync()
    {
        if (Admin is null) return;
        await using (var admin = NpgsqlDataSource.Create(Admin))
            await admin.CreateCommand($"CREATE DATABASE {database}").ExecuteNonQueryAsync();
        source = NpgsqlDataSource.Create(new NpgsqlConnectionStringBuilder(Admin) { Database = database }.ConnectionString);
        await SqlMigrationRunner.ApplyAsync(source);
        await using var conn = await source.OpenConnectionAsync();
        await conn.ExecuteAsync("""
            INSERT INTO users (id) VALUES (@pm), (@starter), (@member);
            INSERT INTO workspaces (id, name, owner_id) VALUES (@workspace, 'test', @pm);
            INSERT INTO workspace_members (workspace_id, user_id, role, is_pm)
            VALUES (@workspace, @pm, 'PM', true), (@workspace, @starter, 'MEMBER', false),
                   (@workspace, @member, 'MEMBER', false);
            WITH channel AS (
                INSERT INTO channels (workspace_id, type, name) VALUES (@workspace, 'VOICE', 'test') RETURNING id
            )
            INSERT INTO meetings (id, workspace_id, channel_id, started_by)
            SELECT @meeting, @workspace, id, @starter FROM channel;
            INSERT INTO meeting_utterances (id, meeting_id, uttr_seq, content) VALUES (@utterance, @meeting, 1, 'test');
            """, new { workspace, pm, starter, member, meeting, utterance });

        var secret = Guid.NewGuid().ToString();
        var config = new ConfigurationBuilder().AddInMemoryCollection().Build();
        config["AmbientServer:InternalSecret"] = secret;
        controller = new(source, config, null!, NullLogger<InternalAiCardsController>.Instance)
        {
            ControllerContext = new ControllerContext { HttpContext = new DefaultHttpContext() }
        };
        controller.Request.Headers["X-Internal-Secret"] = secret;
    }

    public async Task DisposeAsync()
    {
        if (source is null) return;
        await source.DisposeAsync();
        await using var admin = NpgsqlDataSource.Create(Admin!);
        await admin.CreateCommand($"DROP DATABASE IF EXISTS {database} WITH (FORCE)").ExecuteNonQueryAsync();
    }

    private InternalCardCandidate Card(string? proposer, string type = "voice") =>
        new(type, JsonSerializer.SerializeToElement(new object[] { 1, "invalid", utterance }), "todo", null,
            JsonSerializer.SerializeToElement(new { title = "test" }), null,
            JsonSerializer.SerializeToElement(new[] { "a", "b", "c" }), Guid.NewGuid().ToString(),
            proposer_id: proposer, meeting_id: meeting);

    private async Task<Guid> Insert(InternalCardCandidate card, Guid expected)
    {
        await controller.Ingest(new(workspace, [card]), default);
        await using var conn = await source!.OpenConnectionAsync();
        var row = await conn.QuerySingleAsync<(Guid Id, Guid? Proposer)>(
            "SELECT id, proposer_id FROM approval_cards WHERE idempotency_key = @key", new { key = card.idempotency_key });
        Assert.Equal(expected, row.Proposer);
        return row.Id;
    }

    [Fact]
    public async Task ActiveSpeakerWinsAndVoiceFallsBackToMeetingStarter()
    {
        if (Admin is null) return;
        await Insert(Card(member.ToString()), member);
        await Insert(Card("guest") with { source_ids = JsonSerializer.SerializeToElement(Array.Empty<string>()) }, starter);
        await Insert(Card(Guid.NewGuid().ToString()) with { meeting_id = null }, starter);
        await Insert(Card(null) with { meeting_id = Guid.NewGuid() }, pm);
    }

    [Fact]
    public async Task ChatAndVoiceWithoutActiveStarterFallBackToPm()
    {
        if (Admin is null) return;
        await Insert(Card(null, "chat"), pm);
        await Insert(Card(Guid.Empty.ToString(), "chat"), pm);
        await using var conn = await source!.OpenConnectionAsync();
        await conn.ExecuteAsync("UPDATE users SET deleted_at = now() WHERE id = @member", new { member });
        await Insert(Card(member.ToString(), "chat"), pm);
        await conn.ExecuteAsync("DELETE FROM workspace_members WHERE user_id = @starter", new { starter });
        await Insert(Card(starter.ToString()), pm);
    }

    [Fact]
    public async Task MergePreservesFirstSpeakerAndStopsAtAwaitingConsent()
    {
        if (Admin is null) return;
        var id = await Insert(Card(member.ToString()), member);
        var merge = Card(starter.ToString()) with { merge_card_id = id, expected_version = 1 };
        await controller.Ingest(new(workspace, [merge]), default);
        await using var conn = await source!.OpenConnectionAsync();
        const string sql = "SELECT proposer_id, version FROM approval_cards";
        Assert.Equal((member, 2), await conn.QuerySingleAsync<(Guid, int)>(sql));
        await conn.ExecuteAsync("UPDATE approval_cards SET status = 'awaiting_consent' WHERE id = @id", new { id });
        await controller.Ingest(new(workspace, [merge with { expected_version = 2 }]), default);
        Assert.Equal((member, 2), await conn.QuerySingleAsync<(Guid, int)>(sql));
    }
}
