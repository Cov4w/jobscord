using System.Net;
using System.Text.Json;
using MainServer.Controllers;
using MainServer.Services;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.SignalR;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using RtcServer.Controllers;
using RtcServer.Hubs;
using Xunit;

namespace Jobscord.Tests;

// FN-003 PM 위임 통지: PUT W/pms → (커밋 후) RtcServer → 워크스페이스 그룹 PmChanged(workspace_id, user_id)
public sealed class PmChangedTests
{
    private readonly Guid workspace = Guid.NewGuid(), pm = Guid.NewGuid(), member = Guid.NewGuid();

    private static IConfiguration Config(string? secret = "s3cret", string? url = "http://rtc:8080/") =>
        new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["AmbientServer:InternalSecret"] = secret, ["RtcServer:InternalUrl"] = url
        }).Build();

    private (WorkspacesController Controller, Publisher Events, Response Response) Main(string? error = null)
    {
        var context = MeControllerTests.Context(pm);
        var response = new Response();
        context.HttpContext.Features.Set<IHttpResponseFeature>(response);
        var events = new Publisher();
        var repo = new WorkspacesControllerTests.Workspaces { Members = [pm, member], Completed = error == "WORKSPACE_COMPLETED" };
        return (new(repo, null!, null!, null!, events) { ControllerContext = context }, events, response);
    }

    [Fact]
    public async Task DelegateNotifiesOnlyAfterResponse()
    {
        var (controller, events, response) = Main();
        Assert.IsType<OkObjectResult>(await controller.UpdatePms(workspace, new([member]), default));
        Assert.Empty(events.Sent); // 아직 커밋 전

        await response.CompleteAsync();
        Assert.Equal((workspace, member), Assert.Single(events.Sent));
    }

    [Fact]
    public async Task FailedCommitDoesNotNotify()
    {
        var (controller, events, response) = Main();
        await controller.UpdatePms(workspace, new([member]), default);
        response.StatusCode = 500;
        await response.CompleteAsync();
        Assert.Empty(events.Sent);
    }

    [Fact]
    public async Task NoChangeOrErrorDoesNotNotify()
    {
        var (same, sameEvents, sameResponse) = Main();
        Assert.IsType<OkObjectResult>(await same.UpdatePms(workspace, new([pm]), default)); // 자기 자신
        await sameResponse.CompleteAsync();
        Assert.Empty(sameEvents.Sent);

        var (done, doneEvents, doneResponse) = Main("WORKSPACE_COMPLETED");
        Assert.IsType<ConflictObjectResult>(await done.UpdatePms(workspace, new([member]), default));
        await doneResponse.CompleteAsync();
        Assert.Empty(doneEvents.Sent);
    }

    [Fact]
    public async Task PublisherPostsToRtcServer()
    {
        var handler = new Handler(HttpStatusCode.Accepted);
        await new RtcEventPublisher(new(handler), Config(), NullLogger<RtcEventPublisher>.Instance).PmChangedAsync(workspace, member);
        Assert.Equal("http://rtc:8080/internal/events/pm-changed", handler.Url);
        Assert.Equal("s3cret", handler.Secret);
        // RtcServer가 받는 모양 그대로 읽힌다
        Assert.Equal(new PmChangedEvent(workspace, member), JsonSerializer.Deserialize<PmChangedEvent>(handler.Body!, JsonSerializerOptions.Web));
    }

    // 채팅 서버가 꺼져 있거나 설정이 없어도 예외가 밖으로 나가지 않는다
    [Fact]
    public async Task PublisherNeverThrows()
    {
        await new RtcEventPublisher(new(new Handler(null)), Config(), NullLogger<RtcEventPublisher>.Instance).PmChangedAsync(workspace, member);
        var unused = new Handler(HttpStatusCode.Accepted);
        await new RtcEventPublisher(new(unused), Config(secret: ""), NullLogger<RtcEventPublisher>.Instance).PmChangedAsync(workspace, member);
        await new RtcEventPublisher(new(unused), Config(url: null), NullLogger<RtcEventPublisher>.Instance).PmChangedAsync(workspace, member);
        Assert.Null(unused.Url);
    }

    [Fact]
    public async Task RtcServerSendsToWorkspaceGroup()
    {
        var hub = new Hub();
        var controller = Rtc(hub, "s3cret");
        Assert.IsType<AcceptedResult>(await controller.PmChanged(new(workspace, member), default));
        Assert.Equal(workspace.ToString(), hub.GroupName);
        Assert.Equal("PmChanged", hub.Method);
        Assert.Equal([workspace, member], hub.Args!);
    }

    [Theory]
    [InlineData("")]
    [InlineData("wrong")]
    public async Task RtcServerRejectsBadSecret(string secret)
    {
        var hub = new Hub();
        Assert.IsType<UnauthorizedResult>(await Rtc(hub, secret).PmChanged(new(workspace, member), default));
        Assert.IsType<UnauthorizedResult>(await Rtc(hub, secret).AiCardCreated(new(workspace, member, "todo", null), default));
        Assert.Null(hub.Method);
    }

    private static InternalEventsController Rtc(Hub hub, string secret)
    {
        var http = new DefaultHttpContext();
        http.Request.Headers["X-Internal-Secret"] = secret;
        return new(hub, Config()) { ControllerContext = new() { HttpContext = http } };
    }

    private sealed class Publisher : IRtcEventPublisher
    {
        public List<(Guid, Guid)> Sent { get; } = [];
        public Task PmChangedAsync(Guid workspaceId, Guid userId)
        {
            Sent.Add((workspaceId, userId));
            return Task.CompletedTask;
        }
    }

    private sealed class Response : HttpResponseFeature
    {
        private readonly List<(Func<object, Task> Callback, object State)> completed = [];
        public override void OnCompleted(Func<object, Task> callback, object state) => completed.Add((callback, state));
        public async Task CompleteAsync()
        {
            foreach (var (callback, state) in completed) await callback(state);
        }
    }

    private sealed class Handler(HttpStatusCode? status) : HttpMessageHandler
    {
        public string? Url, Secret, Body;
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            if (status is null) throw new HttpRequestException("connection refused");
            Url = request.RequestUri!.ToString();
            Secret = request.Headers.GetValues("X-Internal-Secret").Single();
            Body = await request.Content!.ReadAsStringAsync(ct);
            return new(status.Value);
        }
    }

    private sealed class Hub : IHubContext<ChatHub>, IHubClients, IClientProxy
    {
        public string? GroupName, Method;
        public object?[]? Args;
        public IHubClients Clients => this;
        public IGroupManager Groups => throw new NotSupportedException();
        public IClientProxy Group(string groupName) { GroupName = groupName; return this; }
        public Task SendCoreAsync(string method, object?[] args, CancellationToken ct = default)
        {
            (Method, Args) = (method, args);
            return Task.CompletedTask;
        }
        public IClientProxy All => throw new NotSupportedException();
        public IClientProxy AllExcept(IReadOnlyList<string> excludedConnectionIds) => throw new NotSupportedException();
        public IClientProxy Client(string connectionId) => throw new NotSupportedException();
        IClientProxy IHubClients<IClientProxy>.Clients(IReadOnlyList<string> connectionIds) => throw new NotSupportedException();
        public IClientProxy GroupExcept(string groupName, IReadOnlyList<string> excludedConnectionIds) => throw new NotSupportedException();
        IClientProxy IHubClients<IClientProxy>.Groups(IReadOnlyList<string> groupNames) => throw new NotSupportedException();
        public IClientProxy User(string userId) => throw new NotSupportedException();
        public IClientProxy Users(IReadOnlyList<string> userIds) => throw new NotSupportedException();
    }
}
