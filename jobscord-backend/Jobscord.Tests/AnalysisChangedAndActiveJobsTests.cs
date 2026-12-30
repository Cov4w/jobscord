using System.Net;
using System.Text.Json;
using MainServer.Controllers;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.SignalR;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using RtcServer.Controllers;
using RtcServer.Hubs;
using Xunit;

namespace Jobscord.Tests;

public sealed class AnalysisChangedAndActiveJobsTests
{
    private readonly Guid workspace = Guid.NewGuid(), viewer = Guid.NewGuid();
    private readonly Hub hub = new();
    private readonly IConfiguration config = new ConfigurationBuilder().AddInMemoryCollection(
        new Dictionary<string, string?>
        {
            ["AmbientServer:InternalSecret"] = "test-only",
            ["AmbientServer:BaseUrl"] = "http://ambient_service:8091/"
        }).Build();

    private InternalEventsController Rtc(string? secret = "test-only")
    {
        var http = new DefaultHttpContext();
        if (secret != null) http.Request.Headers["X-Internal-Secret"] = secret;
        return new(hub, config) { ControllerContext = new() { HttpContext = http } };
    }

    [Theory]
    [InlineData(null)]
    [InlineData("wrong")]
    public async Task RequiresSecret(string? secret)
    {
        var ev = new AnalysisChangedEvent("job", workspace, "minutes", "started", 1);
        Assert.IsType<UnauthorizedResult>(await Rtc(secret).AnalysisChanged(ev, default));
        Assert.Null(hub.Method);
    }

    [Fact]
    public async Task InvalidEventsNeverBroadcast()
    {
        var ev = new AnalysisChangedEvent("job", workspace, "minutes", "started", 1);
        foreach (var invalid in new[]
        {
            ev with { job_id = "" }, ev with { workspace_id = Guid.Empty }, ev with { kind = "other" },
            ev with { phase = "pending" }, ev with { seq = 0 }, ev with { kind = "qa" },
            ev with { kind = "qa", viewer_id = Guid.Empty }
        })
            Assert.IsType<BadRequestResult>(await Rtc().AnalysisChanged(invalid, default));
        Assert.Null(hub.Method);
    }

    [Theory]
    [InlineData("minutes", "started")]
    [InlineData("approval_card", "completed")]
    [InlineData("qa", "failed")]
    public async Task BroadcastsOnlyToIntendedAudience(string kind, string phase)
    {
        var ev = new AnalysisChangedEvent("job", workspace, kind, phase, 2, viewer);
        Assert.IsType<AcceptedResult>(await Rtc().AnalysisChanged(ev, default));
        Assert.Equal(kind == "qa" ? viewer.ToString() : null, hub.UserId);
        Assert.Equal(kind == "qa" ? null : workspace.ToString(), hub.GroupName);
        Assert.Equal("AnalysisChanged", hub.Method);
        Assert.Equal(JsonSerializer.Serialize(new { ev.job_id, ev.workspace_id, kind, phase, ev.seq }),
            JsonSerializer.Serialize(Assert.Single(hub.Args!)));
    }

    private ActiveJobsController Main(bool member, Func<HttpRequestMessage, HttpResponseMessage> send) =>
        new(new UiSupportApisTests.Stub { Member = member }, new Factory(send), config,
            NullLogger<ActiveJobsController>.Instance) { ControllerContext = MeControllerTests.Context(viewer) };

    [Fact]
    public async Task NonMemberCannotProxy()
    {
        var controller = Main(false, _ => throw new NotSupportedException());
        Assert.IsType<ForbidResult>(await controller.List(workspace, default));
    }

    [Fact]
    public async Task ProxiesAuthenticatedViewerAndWorkspace()
    {
        var json = JsonSerializer.Serialize(new[] { new { job_id = "job", workspace_id = workspace,
            kind = "qa", phase = "started", seq = 1 } });
        var controller = Main(true, request =>
        {
            Assert.Equal(HttpMethod.Get, request.Method);
            Assert.Equal($"http://ambient_service:8091/internal/ai/active-jobs?workspace_id={workspace}&viewer_id={viewer}",
                request.RequestUri!.ToString());
            Assert.Equal("test-only", Assert.Single(request.Headers.GetValues("X-Internal-Secret")));
            return new(HttpStatusCode.OK) { Content = new StringContent(json) };
        });
        var result = Assert.IsType<OkObjectResult>(await controller.List(workspace, default));
        Assert.Equal(json, JsonSerializer.Serialize(result.Value));
    }

    [Theory]
    [InlineData("offline")]
    [InlineData("timeout")]
    [InlineData("500")]
    [InlineData("invalid")]
    [InlineData("[{}]")]
    [InlineData("AmbientServer:BaseUrl")]
    [InlineData("AmbientServer:InternalSecret")]
    public async Task UnavailableAmbientReturnsEmptyList(string failure)
    {
        if (failure.StartsWith("AmbientServer:")) config[failure] = "";
        var controller = Main(true, _ => failure switch
        {
            "offline" => throw new HttpRequestException(),
            "timeout" => throw new TaskCanceledException(),
            "500" => new(HttpStatusCode.InternalServerError),
            "invalid" or "[{}]" => new(HttpStatusCode.OK) { Content = new StringContent(failure) },
            _ => throw new NotSupportedException()
        });
        var result = Assert.IsType<OkObjectResult>(await controller.List(workspace, default));
        Assert.Equal("[]", JsonSerializer.Serialize(result.Value));
    }

    private sealed class Factory(Func<HttpRequestMessage, HttpResponseMessage> send) : HttpMessageHandler, IHttpClientFactory
    {
        public HttpClient CreateClient(string name) => new(this, false);
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct) =>
            Task.FromResult(send(request));
    }

    private sealed class Hub : IHubContext<ChatHub>, IHubClients, IClientProxy
    {
        public string? GroupName, UserId, Method;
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
        public IClientProxy User(string userId) { UserId = userId; return this; }
        public IClientProxy Users(IReadOnlyList<string> userIds) => throw new NotSupportedException();
    }
}
