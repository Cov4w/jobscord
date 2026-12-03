using System.Net.Http.Headers;
using System.Security.Claims;
using AspNet.Security.OAuth.GitHub;
using MainServer.Services;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.HttpOverrides;

// .env 파일 내용을 환경변수로 등록 (builder 생성 전에 호출해야 Configuration에 반영됨)
// GitHub__ClientId 처럼 "__" 로 쓰면 Configuration["GitHub:ClientId"] 로 읽힘
// TraversePath: 실행 위치에서 상위 폴더로 올라가며 .env를 찾음
DotNetEnv.Env.TraversePath().Load();

var builder = WebApplication.CreateBuilder(args);

builder.Services.AddControllers();

// .env 파일(GitHub__ClientId, GitHub__ClientSecret)에서 읽음
// 옵션 람다는 첫 로그인 시점에야 실행되므로, 앱 시작 시 바로 검증하려고 여기서 미리 읽음
var gitHubClientId = RequireSetting(builder.Configuration, "GitHub:ClientId");
var gitHubClientSecret = RequireSetting(builder.Configuration, "GitHub:ClientSecret");
RequireSetting(builder.Configuration, "Jwt:SecretKey"); // RtcServer 접속용 JWT 서명 키

// ── 인증: 쿠키(로그인 상태 유지) + GitHub OAuth(로그인 수단) ──
builder.Services
    .AddAuthentication(options =>
    {
        // 로그인 안 된 요청: 쿠키 핸들러가 받음 → 웹 페이지는 /Account/Login(→ GitHub)으로, /api 는 401
        options.DefaultScheme = CookieAuthenticationDefaults.AuthenticationScheme;
        options.DefaultChallengeScheme = CookieAuthenticationDefaults.AuthenticationScheme;
    })
    .AddCookie(options =>
    {
        options.LoginPath = "/Account/Login";
        options.LogoutPath = "/Account/Logout";

        // /api 요청은 GitHub로 리다이렉트하지 않고 401/403 을 돌려줌 (웹 화면이 fetch로 호출하기 때문)
        options.Events.OnRedirectToLogin = ctx =>
        {
            if (ctx.Request.Path.StartsWithSegments("/api")) ctx.Response.StatusCode = StatusCodes.Status401Unauthorized;
            else ctx.Response.Redirect(ctx.RedirectUri);
            return Task.CompletedTask;
        };
        options.Events.OnRedirectToAccessDenied = ctx =>
        {
            ctx.Response.StatusCode = StatusCodes.Status403Forbidden;
            return Task.CompletedTask;
        };
    })
    .AddGitHub(options =>
    {
        options.ClientId = gitHubClientId;
        options.ClientSecret = gitHubClientSecret;

        // 콜백 경로 (GitHub OAuth App의 Authorization callback URL과 일치해야 함)
        options.CallbackPath = "/signin-github";

        // repo: 비공개 레포 포함 접근, read:user: 프로필 정보
        options.Scope.Add("read:user");
        options.Scope.Add("repo");

        // access_token 을 인증 쿠키에 저장 → HttpContext.GetTokenAsync("access_token")으로 꺼내 씀
        options.SaveTokens = true;

        // 다른 계정 선택
        options.AdditionalAuthorizationParameters["prompt"] = "select_account";

        // GitHub 로그인 성공 직후: users 테이블에 가입/갱신하고, jobscord 사용자 Id(Guid)를 쿠키 클레임에 추가
        options.Events.OnCreatingTicket = async ctx =>
        {
            var identity = ctx.Identity!;
            var gitHubId = long.Parse(identity.FindFirst(ClaimTypes.NameIdentifier)!.Value);
            var login = identity.FindFirst(ClaimTypes.Name)?.Value ?? $"github-{gitHubId}";
            var name = identity.FindFirst(GitHubAuthenticationConstants.Claims.Name)?.Value;
            var avatarUrl = ctx.User.TryGetProperty("avatar_url", out var a) ? a.GetString() : null;

            var users = ctx.HttpContext.RequestServices.GetRequiredService<UserRepository>();
            var userId = await users.UpsertGitHubUserAsync(gitHubId, login, name, avatarUrl);

            identity.AddClaim(new Claim(CurrentUser.UserIdClaim, userId.ToString()));
        };
    });

builder.Services.AddAuthorization();

// ── GitHub REST API 호출용 Typed HttpClient ──
builder.Services.AddHttpClient<GitHubApiService>(client =>
{
    client.BaseAddress = new Uri("https://api.github.com/");
    client.DefaultRequestHeaders.UserAgent.Add(new ProductInfoHeaderValue("Jobscord", "1.0")); // GitHub API는 User-Agent 필수
    client.DefaultRequestHeaders.Accept.Add(new MediaTypeWithQualityHeaderValue("application/vnd.github+json"));
    client.DefaultRequestHeaders.Add("X-GitHub-Api-Version", "2022-11-28");
});

builder.Services.AddSingleton<UserRepository>();
builder.Services.AddSingleton<WorkspaceRepository>();
builder.Services.AddSingleton<JwtTokenService>();

var app = builder.Build();

var forwardedHeadersOptions = new ForwardedHeadersOptions
{
    ForwardedHeaders = ForwardedHeaders.XForwardedFor | ForwardedHeaders.XForwardedProto
};
forwardedHeadersOptions.KnownNetworks.Clear();
forwardedHeadersOptions.KnownProxies.Clear();
app.UseForwardedHeaders(forwardedHeadersOptions);

if (!app.Environment.IsDevelopment())
{
    app.UseHsts();
}

// 웹 화면 (wwwroot/index.html)
app.UseDefaultFiles();
app.UseStaticFiles();

app.UseAuthentication();
app.UseAuthorization();

app.MapControllers();
app.MapGet("/health", () => Results.Ok(new { status = "ok", service = "main_server" }));

app.Run();

// 빈 값("")도 설정 누락으로 처리
static string RequireSetting(IConfiguration config, string key)
{
    var value = config[key];
    if (string.IsNullOrWhiteSpace(value))
    {
        throw new InvalidOperationException(
            $"'{key}' 설정이 없습니다. .env 파일에 {key.Replace(":", "__")}=값 을 추가하세요.");
    }
    return value;
}
