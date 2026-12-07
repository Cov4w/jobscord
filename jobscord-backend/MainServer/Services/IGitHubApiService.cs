using MainServer.Models;

namespace MainServer.Services;

public interface IGitHubApiService
{
    Task<GitHubUser> GetUserAsync(string accessToken, CancellationToken ct = default);
    Task<List<GitHubRepo>> GetReposAsync(string accessToken, CancellationToken ct = default);
}
