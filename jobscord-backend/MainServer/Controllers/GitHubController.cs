using System.Net;
using MainServer.Models;
using MainServer.Services;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace MainServer.Controllers;

[ApiController]
[Route("api/github")]
[Authorize]
public sealed class GitHubController(IGitHubApiService gitHub) : ControllerBase
{
    // 로그인한 사용자의 GitHub 프로필 + 레포 목록
    [HttpGet("repos")]
    public async Task<IActionResult> Repos(CancellationToken ct)
    {
        // 현재는 인증 쿠키에 저장된 토큰 사용 (SaveTokens = true)
        // TODO: UserDB에 토큰을 저장하게 되면 DB에서 사용자 토큰 조회로 교체
        var accessToken = await HttpContext.GetTokenAsync("access_token");
        if (string.IsNullOrEmpty(accessToken))
        {
            return await ReLogin();
        }

        try
        {
            var userTask = gitHub.GetUserAsync(accessToken, ct);
            var reposTask = gitHub.GetReposAsync(accessToken, ct);
            await Task.WhenAll(userTask, reposTask);

            return Ok(new GitHubReposViewModel
            {
                User = userTask.Result,
                Repos = reposTask.Result,
            });
        }
        catch (HttpRequestException ex) when (ex.StatusCode == HttpStatusCode.Unauthorized)
        {
            // 사용자가 GitHub에서 앱 권한을 취소했거나 토큰이 무효화된 경우
            return await ReLogin();
        }
    }

    // 쿠키를 지우고 401 → 웹 화면이 로그인 화면으로 이동
    private async Task<IActionResult> ReLogin()
    {
        await HttpContext.SignOutAsync(CookieAuthenticationDefaults.AuthenticationScheme);
        return Unauthorized();
    }
}
