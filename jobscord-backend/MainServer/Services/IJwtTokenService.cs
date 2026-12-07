namespace MainServer.Services;

public interface IJwtTokenService
{
    (string Token, DateTime ExpiresAt) Issue(Guid userId, string login);
}
