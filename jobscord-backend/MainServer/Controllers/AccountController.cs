using AspNet.Security.OAuth.GitHub;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Mvc;

namespace MainServer.Controllers;

public class AccountController : Controller
{
    // GitHub 로그인 시작 → GitHub 인증 페이지로 리다이렉트
    // 인증이 끝나면 /signin-github 콜백을 미들웨어가 처리하고 returnUrl로 돌아옴
    [HttpGet("/Account/Login")]
    public IActionResult Login(string? returnUrl = null)
    {
        if (string.IsNullOrEmpty(returnUrl) || !Url.IsLocalUrl(returnUrl))
        {
            returnUrl = "/";
        }

        return Challenge(
            new AuthenticationProperties { RedirectUri = returnUrl },
            GitHubAuthenticationDefaults.AuthenticationScheme);
    }

    // 로그아웃: 쿠키 삭제 (GitHub 자체 로그인 세션은 유지됨)
    // 웹 화면(정적 페이지)에서 form POST로 호출. 인증 쿠키는 SameSite=Lax 라 다른 사이트의 POST에는 실리지 않음
    [HttpPost("/Account/Logout")]
    public IActionResult Logout()
    {
        return SignOut(
            new AuthenticationProperties { RedirectUri = "/" },
            CookieAuthenticationDefaults.AuthenticationScheme);
    }
}
