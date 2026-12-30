using System.Net.Http.Headers;
using System.Security.Claims;
using AspNet.Security.OAuth.GitHub;
using Jobscord.Shared.Extensions;
using Jobscord.Shared.Security;
using MainServer.Options;
using MainServer.Repositories;
using MainServer.Services;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Authentication.Google;
using Microsoft.AspNetCore.HttpOverrides;

// .env 파일 내용을 환경변수로 등록 (builder 생성 전에 호출해야 Configuration에 반영됨)
// GitHub__ClientId 처럼 "__" 로 쓰면 Configuration["GitHub:ClientId"] 로 읽힘
// TraversePath: 실행 위치에서 상위 폴더로 올라가며 .env를 찾음
DotNetEnv.Env.TraversePath().Load();

var builder = WebApplication.CreateBuilder(args);

builder.Services.AddControllers();
builder.Services.AddJobscordCore(builder.Configuration);

// 강타입 옵션 등록 및 시작 시 검증
builder.Services.AddOptions<TokenVaultOptions>()
    .Bind(builder.Configuration.GetSection(TokenVaultOptions.SectionName))
    .PostConfigure(options =>
    {
        if (builder.Environment.IsDevelopment() && string.IsNullOrEmpty(options.EncryptionKeyBase64))
            options.EncryptionKeyBase64 = Convert.ToBase64String(System.Security.Cryptography.RandomNumberGenerator.GetBytes(32));
    });
builder.Services.AddSingleton<ITokenCipher, AesGcmTokenCipher>();

builder.Services.AddOptions<GitHubOptions>()
    .Bind(builder.Configuration.GetSection(GitHubOptions.SectionName))
    .ValidateDataAnnotations()
    .ValidateOnStart();

builder.Services.AddOptions<MainServer.Options.GoogleOptions>()
    .Bind(builder.Configuration.GetSection(MainServer.Options.GoogleOptions.SectionName))
    .ValidateDataAnnotations()
    .ValidateOnStart();

builder.Services.AddOptions<RtcServerOptions>()
    .Bind(builder.Configuration.GetSection(RtcServerOptions.SectionName))
    .ValidateDataAnnotations()
    .ValidateOnStart();

var gitHubOptions = builder.Configuration.GetSection(GitHubOptions.SectionName).Get<GitHubOptions>()
    ?? new GitHubOptions();

if (string.IsNullOrWhiteSpace(gitHubOptions.ClientId) || string.IsNullOrWhiteSpace(gitHubOptions.ClientSecret))
{
    throw new InvalidOperationException(
        "'GitHub:ClientId' 및 'GitHub:ClientSecret' 설정이 필요합니다. .env 파일에 GitHub__ClientId / GitHub__ClientSecret 값을 추가하세요.");
}

var googleOptions = builder.Configuration.GetSection(MainServer.Options.GoogleOptions.SectionName).Get<MainServer.Options.GoogleOptions>()
    ?? new MainServer.Options.GoogleOptions();

if (string.IsNullOrWhiteSpace(googleOptions.ClientId) || string.IsNullOrWhiteSpace(googleOptions.ClientSecret))
{
    throw new InvalidOperationException(
        "'Google:ClientId' 및 'Google:ClientSecret' 설정이 필요합니다. .env 파일에 Google__ClientId / Google__ClientSecret 값을 추가하세요.");
}

// ── 인증: 쿠키(로그인 상태 유지) + Google OAuth(기본 로그인) + GitHub OAuth(기존 유지) ──
builder.Services
    .AddAuthentication(options =>
    {
        // 로그인 안 된 요청: 쿠키 핸들러가 받음 → 웹 페이지는 /Account/Login(→ Google)으로, /api 는 401
        options.DefaultScheme = CookieAuthenticationDefaults.AuthenticationScheme;
        options.DefaultChallengeScheme = CookieAuthenticationDefaults.AuthenticationScheme;
    })
    .AddCookie(options =>
    {
        options.Cookie.SameSite = SameSiteMode.Lax;
        options.ExpireTimeSpan = TimeSpan.FromDays(30);
        options.SlidingExpiration = true;
        options.Events.OnValidatePrincipal = async ctx =>
        {
            var users = ctx.HttpContext.RequestServices.GetRequiredService<IUserRepository>();
            if (!ctx.Principal.TryGetUserId(out var id) || await users.GetAsync(id, ctx.HttpContext.RequestAborted) is null)
                ctx.RejectPrincipal();
        };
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
        options.Events.OnRemoteFailure = LoginFailed;
        options.ClientId = gitHubOptions.ClientId;
        options.ClientSecret = gitHubOptions.ClientSecret;

        // 콜백 경로 (GitHub OAuth App의 Authorization callback URL과 일치해야 함)
        options.CallbackPath = "/signin-github";

        // repo: 비공개 레포 포함 접근, read:user: 프로필 정보
        options.Scope.Add("read:user");
        options.Scope.Add("repo");

        // 다른 계정 선택
        options.AdditionalAuthorizationParameters["prompt"] = "select_account";

        // GitHub 인증 성공 직후: 프로필 연동 모드면 기존 계정에 연결, 아니면 GitHub 로그인 처리
        options.Events.OnCreatingTicket = async ctx =>
        {
            var identity = ctx.Identity!;
            var gitHubId = long.Parse(identity.FindFirst(ClaimTypes.NameIdentifier)!.Value);
            var login = identity.FindFirst(ClaimTypes.Name)?.Value ?? $"github-{gitHubId}";
            var name = identity.FindFirst(GitHubAuthenticationConstants.Claims.Name)?.Value;
            var avatarUrl = ctx.User.TryGetProperty("avatar_url", out var a) ? a.GetString() : null;

            var users = ctx.HttpContext.RequestServices.GetRequiredService<IUserRepository>();

            if (ctx.Properties.Items.TryGetValue("link_user_id", out var linkUserIdRaw)
                && Guid.TryParse(linkUserIdRaw, out var linkUserId))
            {
                var linked = await users.LinkGitHubAsync(
                    linkUserId, gitHubId, login, avatarUrl, ctx.AccessToken, ctx.HttpContext.RequestAborted);

                identity.AddClaim(new Claim(ClaimsPrincipalExtensions.UserIdClaim, linkUserId.ToString()));
                identity.AddClaim(new Claim("auth_provider", "google"));
                ctx.Properties.RedirectUri = linked ? "/?linked=github" : "/?error=github_already_linked";
                return;
            }

            ctx.Fail("GitHub standalone login is disabled. Sign in with Google and link GitHub in Settings.");
        };
    })
    .AddGoogle(options =>
    {
        options.Events.OnRemoteFailure = LoginFailed;
        options.ClientId = googleOptions.ClientId;
        options.ClientSecret = googleOptions.ClientSecret;

        // 콜백 경로 (Google Cloud Console의 승인된 리디렉션 URI와 일치해야 함)
        options.CallbackPath = "/signin-google";

        // 다른 계정 선택
        options.Events.OnRedirectToAuthorizationEndpoint = ctx =>
        {
            ctx.Response.Redirect(ctx.RedirectUri + "&prompt=select_account");
            return Task.CompletedTask;
        };

        // Google 로그인 성공 직후: users 테이블에 가입/갱신하고, jobscord 사용자 Id(Guid)를 쿠키 클레임에 추가
        options.Events.OnCreatingTicket = async ctx =>
        {
            var identity = ctx.Identity!;
            var googleId = identity.FindFirst(ClaimTypes.NameIdentifier)!.Value;
            var email = identity.FindFirst(ClaimTypes.Email)?.Value ?? $"google-{googleId}";
            var name = identity.FindFirst(ClaimTypes.Name)?.Value;
            var avatarUrl = ctx.User.TryGetProperty("picture", out var p) ? p.GetString() : null;

            var users = ctx.HttpContext.RequestServices.GetRequiredService<IUserRepository>();
            var userId = await users.UpsertGoogleUserAsync(googleId, email, name, avatarUrl, ctx.HttpContext.RequestAborted);

            identity.AddClaim(new Claim(ClaimsPrincipalExtensions.UserIdClaim, userId.ToString()));
            identity.AddClaim(new Claim("auth_provider", "google"));
        };
    })
    // WBS 4.3 · Google 캘린더·문서 실행 권한 연결(금고). 설정은 GoogleVaultService.AddGoogleVault 참고
    .AddGoogleVault(googleOptions);

builder.Services.AddAuthorization();
builder.Services.AddMemoryCache();
builder.Services.AddHttpClient<IRtcEventPublisher, RtcEventPublisher>(client => client.Timeout = TimeSpan.FromSeconds(3))
    .RedactLoggedHeaders(["X-Internal-Secret"]);
builder.Services.AddHttpClient<IGoogleVaultService, GoogleVaultService>(client => client.Timeout = TimeSpan.FromSeconds(15));

builder.Services.Configure<McpServerOptions>(builder.Configuration.GetSection(McpServerOptions.SectionName));
builder.Services.AddHttpClient<IMcpClientService, McpClientService>()
    .ConfigurePrimaryHttpMessageHandler(() => new HttpClientHandler { AllowAutoRedirect = false })
    .RedactLoggedHeaders(["X-Internal-Secret", "X-OAuth-Access-Token"]);


// ── GitHub REST API 호출용 Typed HttpClient ──
builder.Services.AddHttpClient<IGitHubApiService, GitHubApiService>(client =>
{
    client.BaseAddress = new Uri("https://api.github.com/");
    client.DefaultRequestHeaders.UserAgent.Add(new ProductInfoHeaderValue("Jobscord", "1.0")); // GitHub API는 User-Agent 필수
    client.DefaultRequestHeaders.Accept.Add(new MediaTypeWithQualityHeaderValue("application/vnd.github+json"));
    client.DefaultRequestHeaders.Add("X-GitHub-Api-Version", "2022-11-28");
});

builder.Services.AddSingleton<IUserRepository, UserRepository>();
builder.Services.AddSingleton<IWorkspaceRepository, WorkspaceRepository>();
builder.Services.AddSingleton<IJoinRequestRepository, JoinRequestRepository>();
builder.Services.AddSingleton<IContactRepository, ContactRepository>();
builder.Services.AddSingleton<IAiCardRepository, AiCardRepository>();
builder.Services.AddScoped<IAiCardExecutionService, AiCardExecutionService>();
builder.Services.AddSingleton<IJwtTokenService, JwtTokenService>();

var app = builder.Build();
_ = app.Services.GetRequiredService<ITokenCipher>();

if (builder.Configuration.GetValue("Database:AutoMigrate", true))
{
    await SqlMigrationRunner.ApplyAsync(
        app.Services.GetRequiredService<Npgsql.NpgsqlDataSource>(),
        app.Logger);
}

var forwardedHeadersOptions = new ForwardedHeadersOptions
{
    ForwardedHeaders = ForwardedHeaders.XForwardedFor | ForwardedHeaders.XForwardedProto
};
forwardedHeadersOptions.KnownIPNetworks.Clear();
forwardedHeadersOptions.KnownProxies.Clear();
app.UseForwardedHeaders(forwardedHeadersOptions);

app.UseExceptionHandler();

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

static Task LoginFailed(Microsoft.AspNetCore.Authentication.RemoteFailureContext ctx)
{
    ctx.HttpContext.RequestServices.GetRequiredService<ILogger<Program>>()
        .LogWarning(ctx.Failure, "{Provider} OAuth login failed", ctx.Scheme.Name);
    ctx.Response.Redirect("/#loginfail");
    ctx.HandleResponse();
    return Task.CompletedTask;
}
