using System.Security.Claims;

namespace Jobscord.Shared.Security;

public static class ClaimsPrincipalExtensions
{
    // MainServer 쿠키 인증 시 저장되는 jobscord 사용자 Id 클레임
    public const string UserIdClaim = "jobscord:user_id";

    public static bool TryGetUserId(this ClaimsPrincipal? user, out Guid userId)
    {
        userId = Guid.Empty;
        if (user is null) return false;

        var raw = user.FindFirstValue(UserIdClaim)
            ?? user.FindFirstValue(ClaimTypes.NameIdentifier);

        return Guid.TryParse(raw, out userId);
    }

    public static Guid GetRequiredUserId(this ClaimsPrincipal? user)
    {
        if (user.TryGetUserId(out var userId))
            return userId;

        throw new UnauthorizedAccessException("유효한 사용자 식별자 클레임이 없습니다.");
    }
}
