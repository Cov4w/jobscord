using System.Security.Claims;
using Dapper;
using Jobscord.Shared.Security;
using MainServer.Repositories;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.SignalR;
using Npgsql;
using RtcServer.Hubs;
using RtcServer.Models;
using RtcServer.Repositories;
using RtcServer.Services;
using Xunit;

namespace Jobscord.Tests;

// FN-008 허브 동작: 자기 자신·허용되지 않은 상대는 오류 코드로 거절하고 아무에게도 보내지 않는다
public sealed class DirectMessageTests
{
    private readonly Guid me = Guid.NewGuid(), other = Guid.NewGuid();
    private readonly Messages messages = new();
    private readonly Clients clients = new();

    private ChatHub Hub() => new(messages, null!, new Ambient()) { Context = new Caller(me), Clients = clients };

    [Fact]
    public async Task SendsToReceiverAndCaller()
    {
        await Hub().SendDirectMessage(other, "안녕");
        Assert.Equal([$"user:{other}", "caller"], clients.Sent);
    }

    [Fact]
    public async Task RejectsSelf()
    {
        var error = await Assert.ThrowsAsync<HubException>(() => Hub().SendDirectMessage(me, "나에게"));
        Assert.Equal("INVALID_RECIPIENT", error.Message);
        Assert.Equal(0, messages.Calls);
        Assert.Empty(clients.Sent);
    }

    [Fact]
    public async Task RejectsWhenNoCommonWorkspace()
    {
        messages.Allowed = false;
        var error = await Assert.ThrowsAsync<HubException>(() => Hub().SendDirectMessage(other, "안녕"));
        Assert.Equal("DM_NOT_ALLOWED", error.Message);
        Assert.Empty(clients.Sent);
    }

    private sealed class Messages : IMessageRepository
    {
        public bool Allowed = true;
        public int Calls;
        public Task<DirectMessageDto?> CreateDirectMessageAsync(Guid senderId, Guid receiverId, string content, CancellationToken ct = default)
        {
            Calls++;
            return Task.FromResult(Allowed ? new DirectMessageDto(1, senderId, receiverId, content, false, DateTime.UtcNow) : null);
        }
        public Task<IReadOnlyList<WorkspaceMessageDto>> GetWorkspaceMessagesAsync(Guid workspaceId, int limit, CancellationToken ct = default) => throw new NotSupportedException();
        public Task MarkDirectMessagesAsReadAsync(Guid senderId, Guid receiverId, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<IReadOnlyList<DirectMessageDto>> GetDirectMessagesAsync(Guid userId, Guid otherUserId, int limit, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<WorkspaceMessageDto> CreateWorkspaceMessageAsync(Guid workspaceId, Guid senderId, string content, CancellationToken ct = default) => throw new NotSupportedException();
    }

    // 1:1 메시지는 AI로 전달하지 않는다. 호출되면 시험이 실패한다
    private sealed class Ambient : IAmbientForwarder
    {
        public Task ForwardChatAsync(WorkspaceMessageDto message) => throw new InvalidOperationException("DM must not reach Ambient");
    }

    private sealed class Clients : IHubCallerClients
    {
        public List<string> Sent { get; } = [];
        private IClientProxy To(string name) => new Proxy(name, Sent);
        public IClientProxy Caller => To("caller");
        public IClientProxy User(string userId) => To("user:" + userId);
        public IClientProxy All => throw new NotSupportedException();
        public IClientProxy Others => throw new NotSupportedException();
        public IClientProxy OthersInGroup(string groupName) => throw new NotSupportedException();
        public IClientProxy AllExcept(IReadOnlyList<string> excludedConnectionIds) => throw new NotSupportedException();
        public IClientProxy Client(string connectionId) => throw new NotSupportedException();
        IClientProxy IHubClients<IClientProxy>.Clients(IReadOnlyList<string> connectionIds) => throw new NotSupportedException();
        public IClientProxy Group(string groupName) => throw new NotSupportedException();
        public IClientProxy GroupExcept(string groupName, IReadOnlyList<string> excludedConnectionIds) => throw new NotSupportedException();
        public IClientProxy Groups(IReadOnlyList<string> groupNames) => throw new NotSupportedException();
        public IClientProxy Users(IReadOnlyList<string> userIds) => throw new NotSupportedException();
        private sealed class Proxy(string name, List<string> sent) : IClientProxy
        {
            public Task SendCoreAsync(string method, object?[] args, CancellationToken ct = default)
            {
                Assert.Equal("ReceiveDirectMessage", method);
                sent.Add(name);
                return Task.CompletedTask;
            }
        }
    }

    private sealed class Caller(Guid id) : HubCallerContext
    {
        public override string ConnectionId => "c1";
        public override string? UserIdentifier => id.ToString();
        public override ClaimsPrincipal User { get; } =
            new(new ClaimsIdentity([new Claim(ClaimsPrincipalExtensions.UserIdClaim, id.ToString())], "Bearer"));
        public override IDictionary<object, object?> Items { get; } = new Dictionary<object, object?>();
        public override IFeatureCollection Features { get; } = new FeatureCollection();
        public override CancellationToken ConnectionAborted => default;
        public override void Abort() { }
    }
}

// FN-008 SQL을 실제 PostgreSQL로 확인한다.
// 환경 변수 JOBSCORD_TEST_PG(관리자 연결 문자열)가 있을 때만 실행하고, 없으면 아무것도 하지 않고 통과한다.
public sealed class DirectMessageDbTests : IAsyncLifetime
{
    private static readonly string? Admin = Environment.GetEnvironmentVariable("JOBSCORD_TEST_PG");
    private readonly string database = "dm_test_" + Guid.NewGuid().ToString("N");
    private NpgsqlDataSource? source;
    private MessageRepository messages = null!;
    private WorkspaceRepository workspaces = null!;
    private UserRepository users = null!;

    public async Task InitializeAsync()
    {
        if (Admin is null) return;
        await using (var admin = NpgsqlDataSource.Create(Admin))
            await admin.CreateCommand($"CREATE DATABASE {database}").ExecuteNonQueryAsync();
        source = NpgsqlDataSource.Create(new NpgsqlConnectionStringBuilder(Admin) { Database = database }.ConnectionString);
        await using var conn = await source.OpenConnectionAsync();
        foreach (var file in Directory.GetFiles(SqlDir(), "*.sql").Order())
            await conn.ExecuteAsync(await File.ReadAllTextAsync(file));
        messages = new(source);
        workspaces = new(source);
        users = new(source, null!);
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

    private async Task<Guid> User(string name)
    {
        await using var conn = await source!.OpenConnectionAsync();
        return await conn.ExecuteScalarAsync<Guid>("""
            INSERT INTO users (email, google_id, display_name) VALUES (@email, @google, @name) RETURNING id
            """, new { email = name + "@x.com", google = "g-" + name, name });
    }

    private async Task Execute(string sql, object args)
    {
        await using var conn = await source!.OpenConnectionAsync();
        await conn.ExecuteAsync(sql, args);
    }

    private Task Join(Guid workspaceId, Guid userId) =>
        Execute("INSERT INTO workspace_members (workspace_id, user_id) VALUES (@workspaceId, @userId)", new { workspaceId, userId });

    private async Task<bool> Visible(Guid viewer, Guid target) => (await users.GetVisibleAsync(viewer)).Any(u => u.Id == target);

    [Fact]
    public async Task OnlyActiveTeammatesCanSend()
    {
        if (Admin is null) return;
        var (a, b, stranger) = (await User("a"), await User("b"), await User("c"));
        Assert.Null(await messages.CreateDirectMessageAsync(a, b, "아직 남남"));

        var ws = await workspaces.CreateAsync(a, "캡스톤", null);
        await Join(ws.Id, b);
        var sent = await messages.CreateDirectMessageAsync(a, b, "안녕");
        Assert.Equal((a, b, "안녕"), (sent!.SenderId, sent.ReceiverId, sent.Content));
        Assert.NotNull(await messages.CreateDirectMessageAsync(b, a, "네"));
        Assert.Null(await messages.CreateDirectMessageAsync(a, stranger, "모르는 사람"));
        Assert.False(await Visible(a, stranger));

        // 완료한 워크스페이스만 함께 쓰면 보낼 수 없고, 재개하면 다시 된다
        Assert.True(await workspaces.ArchiveAsync(ws.Id, "캡스톤", default));
        Assert.Null(await messages.CreateDirectMessageAsync(a, b, "완료 후"));
        Assert.True(await workspaces.ReopenAsync(ws.Id, default));
        Assert.NotNull(await messages.CreateDirectMessageAsync(a, b, "재개 후"));

        // 다른 활성 워크스페이스가 하나라도 있으면 된다
        var second = await workspaces.CreateAsync(b, "스터디", null);
        await Join(second.Id, a);
        Assert.True(await workspaces.ArchiveAsync(ws.Id, "캡스톤", default));
        Assert.NotNull(await messages.CreateDirectMessageAsync(a, b, "스터디로"));
    }

    [Fact]
    public async Task PastConversationIsReadOnlyForTheTwoPeople()
    {
        if (Admin is null) return;
        var (a, b, third) = (await User("a"), await User("b"), await User("c"));
        var ws = await workspaces.CreateAsync(a, "캡스톤", null);
        await Join(ws.Id, b);
        await Join(ws.Id, third);
        await messages.CreateDirectMessageAsync(a, b, "남길 말");

        // b가 팀을 나감: 새로 보낼 수 없지만 두 사람은 기존 대화를 읽는다
        await Execute("DELETE FROM workspace_members WHERE workspace_id = @Id AND user_id = @b", new { ws.Id, b });
        Assert.Null(await messages.CreateDirectMessageAsync(a, b, "더 보내기"));
        Assert.Null(await messages.CreateDirectMessageAsync(b, a, "더 보내기"));
        Assert.Equal("남길 말", Assert.Single(await messages.GetDirectMessagesAsync(a, b, 50)).Content);
        Assert.Equal("남길 말", Assert.Single(await messages.GetDirectMessagesAsync(b, a, 50)).Content);
        Assert.True(await Visible(a, b));
        Assert.True(await Visible(b, a));
        Assert.False(await Visible(third, b)); // 대화한 적 없는 팀원에게는 나간 사람이 보이지 않는다
        Assert.Empty(await messages.GetDirectMessagesAsync(third, b, 50));

        // 탈퇴한 뒤에도 기존 대화는 남고, 개인정보는 보이지 않는다
        Assert.True(await users.DeleteAccountAsync(b, default));
        Assert.Null(await messages.CreateDirectMessageAsync(a, b, "탈퇴한 사람에게"));
        Assert.Single(await messages.GetDirectMessagesAsync(a, b, 50));
        var gone = Assert.Single(await users.GetVisibleAsync(a), u => u.Id == b);
        Assert.Equal(("탈퇴한 사용자", "", (string?)null), (gone.Name, gone.Login, gone.AvatarUrl));
    }
}
