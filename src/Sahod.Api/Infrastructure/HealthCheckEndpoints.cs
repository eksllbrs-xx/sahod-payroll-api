using Microsoft.AspNetCore.Diagnostics.HealthChecks;
using Sahod.Api.Data;

namespace Sahod.Api.Infrastructure;

public static class HealthCheckEndpoints
{
    private const string ReadyTag = "ready";

    public static IServiceCollection AddSahodHealthChecks(this IServiceCollection services)
    {
        services.AddHealthChecks().AddDbContextCheck<SahodDbContext>("database", tags: [ReadyTag]);
        return services;
    }

    /// <summary>
    /// /health        – liveness: the process is up (no dependencies checked).
    /// /health/ready  – readiness: the app can reach its database and should receive traffic.
    /// </summary>
    public static IEndpointRouteBuilder MapSahodHealthChecks(this IEndpointRouteBuilder app)
    {
        app.MapHealthChecks("/health", new HealthCheckOptions { Predicate = _ => false }).WithTags("Health");
        app.MapHealthChecks("/health/ready", new HealthCheckOptions { Predicate = c => c.Tags.Contains(ReadyTag) }).WithTags("Health");
        return app;
    }
}
