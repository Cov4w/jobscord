using System.Security.Claims;

namespace MainServer.Services;

public static class CurrentUser
{
    // GitHub 로그인 성공 시(OnCreatingTicket) 쿠키에 넣어두는 jobscord 사용자 Id 클레임
    public const string UserIdClaim = "jobscord:user_id";

    public static Guid GetUserId(this ClaimsPrincipal user) =>
        Guid.Parse(user.FindFirstValue(UserIdClaim)!);
}
