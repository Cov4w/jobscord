using System.Net;
using System.Text.Json;
using MainServer.Models;
using MainServer.Options;
using MainServer.Repositories;
using MainServer.Services;
using Microsoft.Extensions.Options;
using Xunit;

namespace Jobscord.Tests;

public class AiCardExecutionServiceTests
{
    private readonly UiSupportApisTests.Stub repo = new()
    {
        Card = new(Guid.NewGuid(), Guid.NewGuid(), "chat", default, "create_event", "approved", null,
            JsonSerializer.SerializeToElement(new { title = "Meeting" }), null, default, 2, "event")
    };
    private readonly Mcp mcp = new();
    private readonly Guid user = Guid.NewGuid();

    internal static AiCardExecutionService Service(IAiCardRepository cards, Mcp client) =>
        new(cards, client, new Users(), Options.Create(new McpServerOptions()));

    private Task<ExecutionOutcome> Execute() => Service(repo, mcp).ExecuteAsync(repo.Card, user, default);

    [Fact]
    public async Task CreatesEventAndReusesRecordedResult()
    {
        var result = await Execute();
        Assert.Equal("calendar.create", mcp.Request?.ToolName);
        Assert.Equal("executed", result.Card.status);
        Assert.Equal("executed", repo.Job?.Status);
        Assert.Equal("result", repo.Job?.ResultId);
        Assert.Equal("result", result.ResultId);
        Assert.Equal("result", (await Execute()).ResultId);
        Assert.Equal(1, mcp.Calls);
    }

    [Theory]
    [InlineData("decision")]
    [InlineData("summary")]
    [InlineData("todo")]
    [InlineData("summary", "target")]
    [InlineData("summary", "destination")]
    [InlineData("minutes", "target")]
    [InlineData("resource", "destination")]
    public async Task InternalOnly(string action, string? key = null)
    {
        var proposal = key is null ? repo.Card.proposal
            : JsonSerializer.SerializeToElement(new Dictionary<string, string> { [key] = "google_docs" });
        repo.Card = repo.Card with { action_type = action, proposal = proposal };
        Assert.Equal("internal", Assert.Single(CardView.From(repo.Card).targets).service);
        Assert.Equal("executed", (await Execute()).Card.status);
        Assert.Null(repo.Job);
        Assert.Equal(0, mcp.Calls);
    }

    [Fact]
    public async Task LiveIssueUsesActingUsersToken()
    {
        repo.Card = repo.Card with { action_type = "todo", proposal = JsonSerializer.SerializeToElement(new { repository_id = 123 }) };
        var service = new AiCardExecutionService(repo, mcp, new Users(user),
            Options.Create(new McpServerOptions { ExecutionMode = "live" }));
        await service.ExecuteAsync(repo.Card, user, default);
        Assert.Equal("issues.create", mcp.Request?.ToolName);
        Assert.Equal("token", mcp.Token);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task UnknownResultBlocksRetry(bool timeout)
    {
        mcp.Error = timeout ? new TaskCanceledException() : new HttpRequestException("UNKNOWN_RESULT", null, HttpStatusCode.ServiceUnavailable);
        var result = await Execute();
        Assert.Equal("approved", result.Card.status);
        Assert.Equal("unknown_result", repo.Job?.Status);
        Assert.Equal("UNKNOWN_RESULT", repo.Job?.LastError);
        Assert.False(result.BlockedUnknownResult);
        Assert.True((await Execute()).BlockedUnknownResult);
        Assert.Equal(1, mcp.Calls);
    }

    [Theory]
    [InlineData(HttpStatusCode.BadRequest, "SCOPE_REQUIRED")]
    [InlineData(HttpStatusCode.BadRequest, "INVALID_ARGUMENTS")]
    [InlineData(HttpStatusCode.Conflict, "KEY_CONFLICT")]
    public async Task FailureKeepsApproval(HttpStatusCode status, string code)
    {
        mcp.Error = new HttpRequestException(code, null, status);
        var result = await Execute();
        Assert.Equal("approved", result.Card.status);
        Assert.Equal("failed", repo.Job?.Status);
        Assert.Equal(code, repo.Job?.LastError);
        Assert.Equal(code, result.ErrorCode);
    }

    [Theory]
    [InlineData("todo", "target", "github", "issues.create", "github", "todo")]
    [InlineData("todo", "repository_id", "owner/repo", "issues.create", "github", "todo")]
    [InlineData("github_issue", "title", "Bug", "issues.create", "github", "github_issue")]
    [InlineData("update_event", "operation", "delete", "calendar.delete", "google_calendar", "event_cancel")]
    [InlineData("update_event", "operation", "cancel", "calendar.delete", "google_calendar", "event_cancel")]
    [InlineData("update_event", "operation", "edit", "calendar.update", "google_calendar", "event_update")]
    public async Task MockRoutesWithoutTokenLookup(string action, string key, string value, string tool, string expectedTarget, string expectedKind)
    {
        var form = JsonSerializer.SerializeToElement(new Dictionary<string, string> { [key] = value });
        repo.Card = repo.Card with { action_type = action, proposal = form };
        var view = CardView.From(repo.Card);
        Assert.Equal(expectedKind, view.kind);
        Assert.Contains(view.targets, t => t.service == expectedTarget);
        await Execute();
        Assert.Equal(tool, mcp.Request?.ToolName);
        Assert.Null(mcp.Token);
    }

    [Fact]
    public async Task CancelFlagMatchesViewKindAndDeleteTool()
    {
        repo.Card = repo.Card with { action_type = "update_event", proposal = JsonSerializer.SerializeToElement(new { cancel = true }) };
        var view = CardView.From(repo.Card);
        Assert.Equal("event_cancel", view.kind);
        Assert.Contains(view.targets, t => t.service == "google_calendar");
        await Execute();
        Assert.Equal("calendar.delete", mcp.Request?.ToolName);
    }

    [Fact]
    public void InternalTodoViewHasNoExternalTarget()
    {
        var card = repo.Card with { action_type = "todo", proposal = JsonSerializer.SerializeToElement(new { title = "할 일" }) };
        var view = CardView.From(card);
        Assert.Single(view.targets);
        Assert.Equal("internal", view.targets[0].service);
    }

    [Fact]
    public async Task LiveCalendarUsesActingUsersGoogleToken()
    {
        var google = new Google(user);
        var service = new AiCardExecutionService(repo, mcp, new Users(),
            Options.Create(new McpServerOptions { ExecutionMode = "live" }), google);
        await service.ExecuteAsync(repo.Card, user, default);
        Assert.Equal("calendar.create", mcp.Request?.ToolName);
        Assert.Equal("google-token", mcp.Token);
    }

    [Fact]
    public async Task MockModeDoesNotReadGoogleToken()
    {
        var service = new AiCardExecutionService(repo, mcp, new Users(), Options.Create(new McpServerOptions()), new Google(null));
        await service.ExecuteAsync(repo.Card, user, default);
        Assert.Null(mcp.Token);
    }

    private sealed class Google(Guid? expectedUser) : IGoogleVaultService
    {
        public Task<string?> GetAccessTokenAsync(Guid userId, CancellationToken ct)
        {
            Assert.NotNull(expectedUser); // mock 모드에서는 부르지 않아야 한다
            Assert.Equal(expectedUser, userId);
            return Task.FromResult<string?>("google-token");
        }
        public Task<bool> SaveAsync(Guid userId, string refreshToken, string? accessToken, TimeSpan? expiresIn, CancellationToken ct) => throw new NotSupportedException();
        public Task<bool> DisconnectAsync(Guid userId, CancellationToken ct) => throw new NotSupportedException();
    }

    internal sealed class Mcp : IMcpClientService
    {
        public int Calls;
        public McpExecuteRequest? Request;
        public string? Token;
        public Exception? Error;

        public Task<McpExecuteResponse> ExecuteAsync(McpExecuteRequest request, string? oauthAccessToken, CancellationToken ct)
        {
            Calls++;
            Request = request;
            Token = oauthAccessToken;
            if (Error != null) throw Error;
            return Task.FromResult(new McpExecuteResponse(request.IdempotencyKey, request.CardId, "executed", "result"));
        }
    }

    private sealed class Users(Guid? expectedUser = null) : IUserRepository
    {
        public Task<Guid> UpsertGitHubUserAsync(long gitHubId, string gitHubUsername, string? name, string? avatarUrl, string? accessToken = null, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<Guid> UpsertGoogleUserAsync(string googleId, string email, string? name, string? avatarUrl, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<bool> LinkGitHubAsync(Guid userId, long gitHubId, string gitHubUsername, string? avatarUrl, string? accessToken, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<bool> UnlinkGitHubAsync(Guid userId, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<GitHubLinkStatus> GetGitHubLinkAsync(Guid userId, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<string?> GetGitHubAccessTokenAsync(Guid userId, CancellationToken ct = default)
        {
            Assert.Equal(expectedUser, userId);
            return Task.FromResult<string?>("token");
        }
        public Task<UserDto?> GetAsync(Guid id, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<IReadOnlyList<UserDto>> GetAllAsync(CancellationToken ct = default) => throw new NotSupportedException();
        public Task<bool> DeleteAccountAsync(Guid userId, CancellationToken ct) => throw new NotSupportedException();
        public Task<UserSettings?> SettingsAsync(Guid userId, SettingsPatch? patch, CancellationToken ct) => throw new NotSupportedException();
        public Task<bool> RevokeVaultAsync(Guid userId, string provider, CancellationToken ct) => throw new NotSupportedException();
        public Task<bool> SaveGoogleVaultTokenAsync(Guid userId, string refreshToken, CancellationToken ct) => throw new NotSupportedException();
        public Task<string?> GetGoogleVaultTokenAsync(Guid userId, CancellationToken ct) => throw new NotSupportedException();
    }
}
