using MainServer.Models;

namespace MainServer.Services;

public record ExecutionOutcome(ApprovalCard Card, string ExecutionStatus, string? ResultId, string? ErrorCode, bool BlockedUnknownResult);

public interface IAiCardExecutionService
{
    Task<ExecutionOutcome> ExecuteAsync(ApprovalCard card, Guid userId, CancellationToken ct);
}
