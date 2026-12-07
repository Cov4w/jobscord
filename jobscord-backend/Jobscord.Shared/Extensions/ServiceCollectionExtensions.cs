using Jobscord.Shared.Middleware;
using Jobscord.Shared.Options;
using Jobscord.Shared.Repositories;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;

namespace Jobscord.Shared.Extensions;

public static class ServiceCollectionExtensions
{
    public static IServiceCollection AddJobscordCore(this IServiceCollection services, IConfiguration configuration)
    {
        services.AddProblemDetails();
        services.AddExceptionHandler<GlobalExceptionHandler>();

        services.AddOptions<JwtOptions>()
            .Bind(configuration.GetSection(JwtOptions.SectionName))
            .ValidateDataAnnotations()
            .ValidateOnStart();

        var connectionString = configuration.GetConnectionString("DefaultConnection");
        if (string.IsNullOrWhiteSpace(connectionString))
        {
            throw new InvalidOperationException(
                "'ConnectionStrings:DefaultConnection' 설정이 없습니다. .env 파일에 ConnectionStrings__DefaultConnection=값 을 추가하세요.");
        }

        services.AddSingleton(_ => NpgsqlDataSource.Create(connectionString));
        services.AddSingleton<IWorkspaceMembershipRepository, WorkspaceMembershipRepository>();

        return services;
    }
}
