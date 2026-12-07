using System.IdentityModel.Tokens.Jwt;
using System.Security.Claims;
using System.Text;
using Jobscord.Shared.Options;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.Tokens;

namespace MainServer.Services;

// RtcServer(SignalR, 메시지 API)에 접근할 때 쓰는 JWT 발급.
// RtcServer는 NameIdentifier 클레임을 사용자 Guid로 읽으므로 그 형식에 맞춘다.
public sealed class JwtTokenService(IOptions<JwtOptions> jwtOptions) : IJwtTokenService
{
    public (string Token, DateTime ExpiresAt) Issue(Guid userId, string login)
    {
        var opts = jwtOptions.Value;
        var key = new SymmetricSecurityKey(Encoding.UTF8.GetBytes(opts.SecretKey));
        var expiresAt = DateTime.UtcNow.AddHours(opts.ExpirationHours);

        var token = new JwtSecurityToken(
            issuer: opts.Issuer,
            audience: opts.Audience,
            claims:
            [
                new Claim(ClaimTypes.NameIdentifier, userId.ToString()),
                new Claim(ClaimTypes.Name, login),
            ],
            expires: expiresAt,
            signingCredentials: new SigningCredentials(key, SecurityAlgorithms.HmacSha256));

        return (new JwtSecurityTokenHandler().WriteToken(token), expiresAt);
    }
}
