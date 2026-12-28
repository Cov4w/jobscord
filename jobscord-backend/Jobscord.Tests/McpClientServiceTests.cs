using System.Net;
using System.Text.Json;
using MainServer.Models;
using MainServer.Options;
using MainServer.Services;
using Microsoft.Extensions.Options;
using Xunit;

namespace Jobscord.Tests;

public class McpClientServiceTests
{
    private static McpPocExecuteRequest Request(string tool) => new()
    {
        IdempotencyKey = "operation", CardId = "card", ExpectedVersion = 2,
        ToolName = tool, OAuthScopeRef = "scope", Arguments = new() { ["title"] = "test" },
        AssigneeId = "assignee"
    };

    private sealed class Handler(Func<HttpRequestMessage, HttpResponseMessage> send) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
            => Task.FromResult(send(request));
    }

    private static McpClientService Client(Func<HttpRequestMessage, HttpResponseMessage> send)
        => new(new HttpClient(new Handler(send)), Options.Create(new McpServerOptions()));

    [Theory]
    [InlineData("calendar.create")]
    [InlineData("calendar.update")]
    [InlineData("calendar.delete")]
    [InlineData("docs.create")]
    [InlineData("issues.create")]
    public async Task SendsOnlyContractFields(string tool)
    {
        var client = Client(message =>
        {
            Assert.Equal(HttpMethod.Post, message.Method);
            Assert.Equal("/mcp/execute", message.RequestUri!.AbsolutePath);
            Assert.Equal("dev-mcp-secret-change-me", Assert.Single(message.Headers.GetValues("X-Internal-Secret")));
            Assert.Equal("dev-token", Assert.Single(message.Headers.GetValues("X-OAuth-Access-Token")));
            using var json = JsonDocument.Parse(message.Content!.ReadAsStream());
            var body = json.RootElement;
            Assert.Equal(6, body.EnumerateObject().Count());
            Assert.Equal("operation", body.GetProperty("idempotency_key").GetString());
            Assert.Equal("card", body.GetProperty("card_id").GetString());
            Assert.Equal(2, body.GetProperty("expected_version").GetInt32());
            Assert.Equal(tool, body.GetProperty("tool_name").GetString());
            Assert.Equal("scope", body.GetProperty("oauth_scope_ref").GetString());
            Assert.Equal("""{"title":"test"}""", body.GetProperty("arguments").GetRawText());
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent("""{"event_id":"operation","card_id":"card","status":"executed","result_id":"result"}""")
            };
        });
        Assert.Equal(new McpExecuteResponse("operation", "card", "executed", "result"),
            await client.ExecuteAsync(Request(tool), "dev-token"));
    }

    [Theory]
    [InlineData("github.update_issue")]
    [InlineData("google_docs.append_summary")]
    public async Task RejectsBeforeSending(string tool)
    {
        var client = Client(_ => throw new InvalidOperationException());
        await Assert.ThrowsAsync<ArgumentException>(() => client.ExecuteAsync(Request(tool)));
    }

    [Theory]
    [InlineData(HttpStatusCode.Conflict, "KEY_CONFLICT")]
    [InlineData(HttpStatusCode.BadRequest, "SCOPE_REQUIRED")]
    [InlineData(HttpStatusCode.ServiceUnavailable, "UNKNOWN_RESULT")]
    public async Task PreservesError(HttpStatusCode status, string code)
    {
        var client = Client(_ => new HttpResponseMessage(status)
        {
            Content = new StringContent(JsonSerializer.Serialize(new { error = code }))
        });
        var error = await Assert.ThrowsAsync<HttpRequestException>(() => client.ExecuteAsync(Request("issues.create")));
        Assert.Equal(status, error.StatusCode);
        Assert.Equal(code, error.Message);
    }

    [Fact]
    public async Task RejectsMismatchedResponse()
    {
        var client = Client(_ => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent("""{"event_id":"other","card_id":"card","status":"executed","result_id":"r"}""")
        });
        await Assert.ThrowsAsync<JsonException>(() => client.ExecuteAsync(Request("issues.create")));
    }
}
