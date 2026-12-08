using System.Net;
using Jobscord.Shared.Security;
using MainServer.Models;
using MainServer.Repositories;
using MainServer.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace MainServer.Controllers;

[ApiController]
[Route("api/github")]
[Authorize]
public sealed class GitHubController(
    IGitHubApiService gitHub,
    IUserRepository users) : ControllerBase
{
    // 로그인(또는 프로필 연동)한 사용자의 GitHub 프로필 + 레포 목록
    [HttpGet("repos")]
    public async Task<IActionResult> Repos(CancellationToken ct)
    {
        var userId = User.GetRequiredUserId();
        var accessToken = await users.GetGitHubAccessTokenAsync(userId, ct);

        if (string.IsNullOrEmpty(accessToken))
        {
            return BadRequest(new { message = "프로필 설정에서 GitHub 계정을 연동해 주세요." });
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
            return BadRequest(new { message = "GitHub 연동이 만료되었거나 권한이 취소되었습니다. 프로필 설정에서 다시 연동해 주세요." });
        }
    }
}
