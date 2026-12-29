using MainServer.Models;

namespace MainServer.Repositories;

public record SyncJob(string IdempotencyKey, string ToolName, string Status, int RetryCount, string? ResultId, string? LastError);

public interface IAiCardRepository
{
    Task<IReadOnlyList<ApprovalCard>> ListAsync(Guid workspaceId, string? status, string? sourceType, CancellationToken ct);
    Task<CardDetail?> GetAsync(Guid workspaceId, Guid cardId, CancellationToken ct);
    Task<ApprovalCard?> UpdateAsync(Guid workspaceId, Guid cardId, EditCard edit, bool approve, CancellationToken ct);
    Task<ApprovalCard?> RejectAsync(Guid workspaceId, Guid cardId, RejectCard request, CancellationToken ct);
    Task<ApprovalCard?> CorrectAsync(Guid workspaceId, Guid cardId, RejectCard request, CancellationToken ct);
    Task<ApprovalCard?> RetryAsync(Guid workspaceId, Guid cardId, RetryCard request, CancellationToken ct);
    Task<SyncJob?> GetSyncJobAsync(Guid workspaceId, string idempotencyKey, CancellationToken ct);
    Task<SyncJob> UpsertSyncJobAsync(Guid workspaceId, Guid cardId, string toolName, string idempotencyKey, CancellationToken ct);
    Task<ApprovalCard?> RecordExecutionResultAsync(Guid workspaceId, Guid cardId, string idempotencyKey,
        string jobStatus, string? resultId, string? lastError, CancellationToken ct);
}
