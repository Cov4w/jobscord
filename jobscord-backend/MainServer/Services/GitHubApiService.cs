using System.Net.Http.Headers;
using MainServer.Models;

namespace MainServer.Services
{
    // GitHub REST API 호출 담당.
    // 토큰을 매개변수로 받으므로, 나중에 토큰 출처를 쿠키 → UserDB로 바꿔도 이 클래스는 그대로 사용 가능.
    public class GitHubApiService
    {
        private readonly HttpClient _http;

        public GitHubApiService(HttpClient http)
        {
            _http = http;
        }

        // 로그인한 사용자 정보: GET /user
        public async Task<GitHubUser> GetUserAsync(string accessToken, CancellationToken ct = default)
        {
            return await GetAsync<GitHubUser>("user", accessToken, ct)
                ?? throw new InvalidOperationException("GitHub 사용자 정보를 읽지 못했습니다.");
        }

        // 로그인한 사용자의 레포 목록 (비공개 포함, 소유/협업/조직 레포 전부): GET /user/repos
        // 레포가 100개를 넘을 수 있으므로 page를 올려가며 모두 가져옴
        public async Task<List<GitHubRepo>> GetReposAsync(string accessToken, CancellationToken ct = default)
        {
            const int perPage = 100;
            const int maxPages = 10; // 안전장치: 최대 1000개
            var result = new List<GitHubRepo>();

            for (var page = 1; page <= maxPages; page++)
            {
                var url = $"user/repos?visibility=all&sort=updated&per_page={perPage}&page={page}";
                var repos = await GetAsync<List<GitHubRepo>>(url, accessToken, ct) ?? [];
                result.AddRange(repos);

                if (repos.Count < perPage) break; // 마지막 페이지
            }

            return result;
        }

        private async Task<T?> GetAsync<T>(string url, string accessToken, CancellationToken ct)
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, url);
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", accessToken);

            using var response = await _http.SendAsync(request, ct);
            response.EnsureSuccessStatusCode(); // 401(토큰 만료/취소) 등은 HttpRequestException으로 던짐

            return await response.Content.ReadFromJsonAsync<T>(ct);
        }
    }
}
