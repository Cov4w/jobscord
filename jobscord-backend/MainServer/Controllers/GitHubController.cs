using System.Net;
using System.Text.RegularExpressions;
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
    IUserRepository users,
    IWorkspaceRepository workspaces) : ControllerBase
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

    [HttpGet("/api/workspaces/{workspaceId:guid}/github/activities")]
    public async Task<IActionResult> Activities(Guid workspaceId, [FromQuery] string? branch, CancellationToken ct)
    {
        var userId = User.GetRequiredUserId();
        var workspace = (await workspaces.GetMineAsync(userId, ct)).FirstOrDefault(w => w.Id == workspaceId);
        if (workspace == null)
            return (await workspaces.GetMembersAsync(workspaceId, ct)).Count == 0 ? NotFound() : Forbid();

        if (string.IsNullOrWhiteSpace(workspace.RepositoryUrl))
            return Ok(new WorkspaceGitHubActivitiesResponse(null, null, [], []));

        var match = Regex.Match(workspace.RepositoryUrl.Trim(),
            @"\Ahttps?://github\.com/([a-z0-9-]+/[a-z0-9_.-]+?)(?:\.git)?/*\z",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        var repository = match.Groups[1].Value;
        if (!match.Success || repository.Split('/')[1] is "." or "..")
            return BadRequest(new { error = "GITHUB_URL", message = "GitHub 저장소 주소를 확인해 주세요." });

        branch = string.IsNullOrWhiteSpace(branch) ? null : branch;
        var token = await users.GetGitHubAccessTokenAsync(userId, ct);
        try
        {
            var branches = gitHub.GetBranchesAsync(repository, token, ct);
            var commits = gitHub.GetCommitsAsync(repository, branch, token, ct);
            var pulls = gitHub.GetPullsAsync(repository, branch, token, ct);
            await Task.WhenAll(branches, commits, pulls);
            var items = commits.Result.Concat(pulls.Result).OrderByDescending(i => i.OccurredAt).ToArray();
            return Ok(new WorkspaceGitHubActivitiesResponse(repository, branch, branches.Result, items));
        }
        catch (HttpRequestException ex) when (ex.StatusCode == HttpStatusCode.Unauthorized)
        {
            return BadRequest(new { error = "GITHUB_TOKEN", message = "GitHub 연동이 만료되었습니다. 프로필 설정에서 다시 연동해 주세요." });
        }
        catch (HttpRequestException ex) when (ex.StatusCode is HttpStatusCode.Forbidden or HttpStatusCode.NotFound)
        {
            return BadRequest(new { error = "GITHUB_ACCESS", message = "저장소를 찾을 수 없거나 접근 권한이 없습니다." });
        }
    }
}
