using AspNet.Security.OAuth.GitHub;
using Jobscord.Shared.Security;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Authentication.Google;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace MainServer.Controllers;

public class AccountController : Controller
{
    // 기본 로그인(Google) → Google 인증 페이지로 리다이렉트
    // remember=true면 30일 영속 쿠키, false면 브라우저 세션 쿠키로 발급
    [HttpGet("/Account/Login")]
    public IActionResult Login(string? returnUrl = null, bool remember = false)
    {
        return ChallengeWithScheme(GoogleDefaults.AuthenticationScheme, returnUrl, remember);
    }

    // FN-001: Google 계정 단일 로그인 원칙 — GitHub 독립 가입·로그인 차단 (연동은 /Account/Link/GitHub 사용)
    [HttpGet("/Account/Login/GitHub")]
    public IActionResult LoginWithGitHub(string? returnUrl = null) =>
        StatusCode(StatusCodes.Status410Gone, new
        {
            error = "GITHUB_LOGIN_DISABLED",
            message = "Google 계정으로 로그인한 뒤 설정에서 GitHub를 연동해 주세요."
        });

    // 로그인된 사용자의 프로필 설정에서 GitHub 계정 연동
    [Authorize]
    [HttpGet("/Account/Link/GitHub")]
    public IActionResult LinkGitHub(string? returnUrl = null)
    {
        if (string.IsNullOrEmpty(returnUrl) || !Url.IsLocalUrl(returnUrl))
        {
            returnUrl = "/";
        }

        var props = new AuthenticationProperties { RedirectUri = returnUrl };
        props.Items["link_user_id"] = User.GetRequiredUserId().ToString();

        return Challenge(props, GitHubAuthenticationDefaults.AuthenticationScheme);
    }

    private IActionResult ChallengeWithScheme(string scheme, string? returnUrl, bool remember)
    {
        if (string.IsNullOrEmpty(returnUrl) || !Url.IsLocalUrl(returnUrl))
        {
            returnUrl = "/";
        }

        var props = new AuthenticationProperties
        {
            RedirectUri = returnUrl,
            IsPersistent = remember,
            ExpiresUtc = remember ? DateTimeOffset.UtcNow.AddDays(30) : null
        };

        return Challenge(props, scheme);
    }

    // 로그아웃: 쿠키 삭제 (외부 OAuth 자체 로그인 세션은 유지됨)
    // 웹 화면(정적 페이지)에서 form POST로 호출. 인증 쿠키는 SameSite=Lax 라 다른 사이트의 POST에는 실리지 않음
    [HttpPost("/Account/Logout")]
    public IActionResult Logout()
    {
        return SignOut(
            new AuthenticationProperties { RedirectUri = "/" },
            CookieAuthenticationDefaults.AuthenticationScheme);
    }
}
