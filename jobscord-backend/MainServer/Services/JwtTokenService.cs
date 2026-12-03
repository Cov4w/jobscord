using System.IdentityModel.Tokens.Jwt;
using System.Security.Claims;
using System.Text;
using Microsoft.IdentityModel.Tokens;

namespace MainServer.Services;

// RtcServer(SignalR, 메시지 API)에 접근할 때 쓰는 JWT 발급.
// RtcServer는 NameIdentifier 클레임을 사용자 Guid로 읽으므로 그 형식에 맞춘다.
public class JwtTokenService(IConfiguration config)
{
    private static readonly TimeSpan Lifetime = TimeSpan.FromHours(6);

    public (string Token, DateTime ExpiresAt) Issue(Guid userId, string login)
    {
        var key = new SymmetricSecurityKey(Encoding.UTF8.GetBytes(config["Jwt:SecretKey"]!));
        var expiresAt = DateTime.UtcNow.Add(Lifetime);

        var token = new JwtSecurityToken(
            issuer: config["Jwt:Issuer"],
            audience: config["Jwt:Audience"],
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
