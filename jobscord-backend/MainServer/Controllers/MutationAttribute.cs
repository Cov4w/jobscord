using System.Security.Cryptography;
using System.Text.Json;
using System.Transactions;
using Dapper;
using Jobscord.Shared.Security;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Filters;
using Npgsql;

namespace MainServer.Controllers;

// Npgsql enlists successive repository connections in the same ambient transaction.
// Close the filter connection before invoking the action to avoid distributed transactions.
[AttributeUsage(AttributeTargets.Method)]
public sealed class MutationAttribute : ActionFilterAttribute
{
    public override async Task OnActionExecutionAsync(ActionExecutingContext context, ActionExecutionDelegate next)
    {
        var http = context.HttpContext;
        var ct = http.RequestAborted;
        var userId = http.User.GetRequiredUserId();
        var key = http.Request.Headers["Idempotency-Key"];
        if (key.Count > 1 || key.ToString().Length > 128 || key.Count == 1 && string.IsNullOrWhiteSpace(key))
        {
            context.Result = new BadRequestResult();
            return;
        }

        var source = http.RequestServices.GetRequiredService<NpgsqlDataSource>();
        using var scope = new TransactionScope(TransactionScopeOption.Required,
            new TransactionOptions { IsolationLevel = IsolationLevel.ReadCommitted }, TransactionScopeAsyncFlowOption.Enabled);
        context.ActionArguments.TryGetValue("workspaceId", out var workspace);
        context.ActionArguments.TryGetValue("provider", out var provider);
        var workspaceId = workspace as Guid?;
        byte[]? hash = null;
        if (workspaceId is null && context.ActionArguments.TryGetValue("inviteId", out var inviteId))
        {
            await using var lookup = await source.OpenConnectionAsync(ct);
            workspaceId = await lookup.ExecuteScalarAsync<Guid?>(new CommandDefinition(
                "SELECT workspace_id FROM workspace_invites WHERE id = @inviteId", new { inviteId }, cancellationToken: ct));
            if (workspaceId is null)
            {
                context.Result = new NotFoundResult();
                return;
            }
        }
        var operation = $"{context.ActionDescriptor.DisplayName}:{workspaceId}:{provider}";
        var args = new { userId, operation, key = key.ToString() };
        await using (var conn = await source.OpenConnectionAsync(ct))
        {
            if (!await conn.ExecuteScalarAsync<bool>(new CommandDefinition(
                "SELECT true FROM users WHERE id = @userId AND deleted_at IS NULL FOR NO KEY UPDATE",
                args, cancellationToken: ct)))
            {
                context.Result = new UnauthorizedResult();
                return;
            }
            if (workspaceId.HasValue)
                await conn.ExecuteAsync(new CommandDefinition("SELECT id FROM workspaces WHERE id = @workspaceId FOR UPDATE",
                    new { workspaceId }, cancellationToken: ct));

            if (key.Count > 0)
            {
                var body = context.ActionArguments.Where(a => a.Value is not CancellationToken).ToDictionary();
                hash = SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(body));
                var previous = await conn.QuerySingleOrDefaultAsync<(byte[] Hash, int Status, string Response)>(
                    new CommandDefinition("""
                        SELECT body_hash, status, response FROM api_mutations
                        WHERE user_id = @userId AND operation = @operation AND request_key = @key
                        """, args, cancellationToken: ct));
                if (previous.Hash != null)
                {
                    context.Result = !previous.Hash.SequenceEqual(hash)
                        ? new ConflictObjectResult(new { error = "KEY_CONFLICT" })
                        : previous.Status == 204 ? new NoContentResult()
                        : new ContentResult { StatusCode = previous.Status, ContentType = "application/json", Content = previous.Response };
                    return;
                }
            }
        }

        var result = await next();
        var status = (result.Result as Microsoft.AspNetCore.Mvc.Infrastructure.IStatusCodeActionResult)?.StatusCode;
        if (result.Exception != null || status is not (>= 200 and < 300)) return;
        if (key.Count > 0)
        {
            var response = JsonSerializer.Serialize((result.Result as ObjectResult)?.Value, JsonSerializerOptions.Web);
            await using var conn = await source.OpenConnectionAsync(ct);
            await conn.ExecuteAsync(new CommandDefinition("""
                INSERT INTO api_mutations(user_id, operation, request_key, body_hash, status, response)
                VALUES (@userId, @operation, @key, @hash, @status, @response)
                """, new { userId, operation, args.key, hash, status, response }, cancellationToken: ct));
        }
        scope.Complete();
    }
}
