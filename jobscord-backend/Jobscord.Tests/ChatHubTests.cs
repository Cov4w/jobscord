using System.Security.Claims;
using Jobscord.Shared.Repositories;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.SignalR;
using RtcServer.Constants;
using RtcServer.Hubs;
using RtcServer.Models;
using RtcServer.Repositories;

namespace Jobscord.Tests;

public sealed class ChatHubTests
{
    [Fact]
    public async Task SendWorkspaceMessage_ThrowsHubExceptionWhenNotMember()
    {
        var repo = new FakeMessageRepository();
        var hub = CreateHub(repo, new FakeMembershipRepository(false), Guid.NewGuid());

        await Assert.ThrowsAsync<HubException>(() =>
            hub.SendWorkspaceMessage(Guid.NewGuid(), "hello"));

        Assert.Equal(0, repo.CreatedWorkspaceMessages);
    }

    [Fact]
    public async Task SendWorkspaceMessage_ThrowsHubExceptionWhenMessageTooLong()
    {
        var repo = new FakeMessageRepository();
        var hub = CreateHub(repo, new FakeMembershipRepository(true), Guid.NewGuid());
        var tooLong = new string('x', ChatConstraints.MaxMessageLength + 1);

        await Assert.ThrowsAsync<HubException>(() =>
            hub.SendWorkspaceMessage(Guid.NewGuid(), tooLong));

        Assert.Equal(0, repo.CreatedWorkspaceMessages);
    }

    [Fact]
    public async Task SendWorkspaceMessage_IgnoresWhitespaceContent()
    {
        var repo = new FakeMessageRepository();
        var hub = CreateHub(repo, new FakeMembershipRepository(true), Guid.NewGuid());

        await hub.SendWorkspaceMessage(Guid.NewGuid(), "   ");

        Assert.Equal(0, repo.CreatedWorkspaceMessages);
    }

    [Fact]
    public async Task SendWorkspaceMessage_BroadcastsToGroupWhenMember()
    {
        var repo = new FakeMessageRepository();
        var clients = new FakeHubCallerClients();
        var hub = CreateHub(repo, new FakeMembershipRepository(true), Guid.NewGuid(), clients);
        var workspaceId = Guid.NewGuid();

        await hub.SendWorkspaceMessage(workspaceId, "hello team");

        Assert.Equal(1, repo.CreatedWorkspaceMessages);
        Assert.Contains(clients.Sent, s => s.Target == $"group:{workspaceId}" && s.Method == "ReceiveWorkspaceMessage");
    }

    [Fact]
    public async Task SendDirectMessage_SendsToReceiverAndCaller()
    {
        var repo = new FakeMessageRepository();
        var clients = new FakeHubCallerClients();
        var senderId = Guid.NewGuid();
        var receiverId = Guid.NewGuid();
        var hub = CreateHub(repo, new FakeMembershipRepository(true), senderId, clients);

        await hub.SendDirectMessage(receiverId, "hi!");

        Assert.Equal(1, repo.CreatedDirectMessages);
        Assert.Contains(clients.Sent, s => s.Target == $"user:{receiverId}" && s.Method == "ReceiveDirectMessage");
        Assert.Contains(clients.Sent, s => s.Target == "caller" && s.Method == "ReceiveDirectMessage");
    }

    private static ChatHub CreateHub(
        IMessageRepository repo,
        IWorkspaceMembershipRepository membership,
        Guid userId,
        FakeHubCallerClients? clients = null)
    {
        return new ChatHub(repo, membership)
        {
            Context = new FakeHubCallerContext(userId),
            Clients = clients ?? new FakeHubCallerClients(),
            Groups = new FakeGroupManager()
        };
    }

    private sealed class FakeMessageRepository : IMessageRepository
    {
        public int CreatedWorkspaceMessages { get; private set; }
        public int CreatedDirectMessages { get; private set; }

        public Task<IReadOnlyList<WorkspaceMessageDto>> GetWorkspaceMessagesAsync(Guid workspaceId, int limit, CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<WorkspaceMessageDto>>([]);

        public Task MarkDirectMessagesAsReadAsync(Guid senderId, Guid receiverId, CancellationToken ct = default) =>
            Task.CompletedTask;

        public Task<IReadOnlyList<DirectMessageDto>> GetDirectMessagesAsync(Guid userId, Guid otherUserId, int limit, CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<DirectMessageDto>>([]);

        public Task<WorkspaceMessageDto> CreateWorkspaceMessageAsync(Guid workspaceId, Guid senderId, string content, CancellationToken ct = default)
        {
            CreatedWorkspaceMessages++;
            return Task.FromResult(new WorkspaceMessageDto(1, workspaceId, senderId, content, DateTime.UtcNow));
        }

        public Task<DirectMessageDto> CreateDirectMessageAsync(Guid senderId, Guid receiverId, string content, CancellationToken ct = default)
        {
            CreatedDirectMessages++;
            return Task.FromResult(new DirectMessageDto(1, senderId, receiverId, content, false, DateTime.UtcNow));
        }
    }

    private sealed class FakeMembershipRepository(bool isMember) : IWorkspaceMembershipRepository
    {
        public Task<bool> IsMemberAsync(Guid workspaceId, Guid userId, CancellationToken ct = default) =>
            Task.FromResult(isMember);
    }

    private sealed class FakeHubCallerContext(Guid userId) : HubCallerContext
    {
        public override string ConnectionId => "test-conn";
        public override string? UserIdentifier => userId.ToString();
        public override ClaimsPrincipal? User { get; } = new(new ClaimsIdentity(
        [
            new Claim(ClaimTypes.NameIdentifier, userId.ToString())
        ], "jwt"));
        public override IDictionary<object, object?> Items { get; } = new Dictionary<object, object?>();
        public override IFeatureCollection Features { get; } = new FeatureCollection();
        public override CancellationToken ConnectionAborted => CancellationToken.None;
        public override void Abort() { }
    }

    private sealed class FakeHubCallerClients : IHubCallerClients
    {
        public List<(string Target, string Method)> Sent { get; } = [];

        public ISingleClientProxy Caller => new RecordingProxy("caller", Sent);
        IClientProxy IHubCallerClients<IClientProxy>.Caller => Caller;
        public IClientProxy All => new RecordingProxy("all", Sent);
        public IClientProxy AllExcept(IReadOnlyList<string> excludedConnectionIds) => new RecordingProxy("all-except", Sent);
        public ISingleClientProxy Client(string connectionId) => new RecordingProxy($"client:{connectionId}", Sent);
        IClientProxy IHubClients<IClientProxy>.Client(string connectionId) => Client(connectionId);
        public IClientProxy Clients(IReadOnlyList<string> connectionIds) => new RecordingProxy("clients", Sent);
        public IClientProxy Group(string groupName) => new RecordingProxy($"group:{groupName}", Sent);
        public IClientProxy GroupExcept(string groupName, IReadOnlyList<string> excludedConnectionIds) => new RecordingProxy($"group-except:{groupName}", Sent);
        public IClientProxy Groups(IReadOnlyList<string> groupNames) => new RecordingProxy("groups", Sent);
        public IClientProxy Others => new RecordingProxy("others", Sent);
        public IClientProxy OthersInGroup(string groupName) => new RecordingProxy($"others-in-group:{groupName}", Sent);
        public IClientProxy User(string userId) => new RecordingProxy($"user:{userId}", Sent);
        public IClientProxy Users(IReadOnlyList<string> userIds) => new RecordingProxy("users", Sent);

        private sealed class RecordingProxy(string target, List<(string Target, string Method)> sent) : ISingleClientProxy
        {
            public Task SendCoreAsync(string method, object?[] args, CancellationToken cancellationToken = default)
            {
                sent.Add((target, method));
                return Task.CompletedTask;
            }

            public Task<T> InvokeCoreAsync<T>(string method, object?[] args, CancellationToken cancellationToken = default) =>
                throw new NotImplementedException();
        }
    }

    private sealed class FakeGroupManager : IGroupManager
    {
        public Task AddToGroupAsync(string connectionId, string groupName, CancellationToken cancellationToken = default) =>
            Task.CompletedTask;

        public Task RemoveFromGroupAsync(string connectionId, string groupName, CancellationToken cancellationToken = default) =>
            Task.CompletedTask;
    }
}
