using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Time.Testing;
using Sahod.Api.Data;

namespace Sahod.IntegrationTests.Infrastructure;

/// <summary>Boots the real Sahod.Api in memory against its own fresh MySQL database, with a controllable clock.</summary>
public sealed class SahodApiFactory(MySqlFixture mySql, IReadOnlyDictionary<string, string?>? settings = null)
    : WebApplicationFactory<Program>
{
    public const string AdminEmail = "admin@sahod.test";
    public const string AdminPassword = "Admin-Password-123";

    // Test-only key; real keys come from the environment.
    private const string TestSigningKey = "integration-tests-signing-key-0123456789-abcdef";

    /// <summary>
    /// Starts at the real current time: the JWT handler checks token expiry against the real clock. Tests move it
    /// forward, e.g. to end a lockout.
    /// </summary>
    public FakeTimeProvider Time { get; } = new(DateTimeOffset.UtcNow);

    public async Task<T> QueryDbAsync<T>(Func<SahodDbContext, Task<T>> query)
    {
        await using var scope = Services.CreateAsyncScope();
        return await query(scope.ServiceProvider.GetRequiredService<SahodDbContext>());
    }

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseEnvironment("Testing");
        builder.UseSetting("ConnectionStrings:SahodDb", mySql.NewDatabaseConnectionString());
        builder.UseSetting("Database:MigrateOnStartup", "true");
        builder.UseSetting("Jwt:SigningKey", TestSigningKey);
        builder.UseSetting("SeedAdmin:Email", AdminEmail);
        builder.UseSetting("SeedAdmin:Password", AdminPassword);
        builder.UseSetting("Auth:RateLimitPermitLimit", "10000");

        foreach (var (key, value) in settings ?? new Dictionary<string, string?>())
        {
            builder.UseSetting(key, value);
        }

        builder.ConfigureServices(services =>
        {
            services.RemoveAll<TimeProvider>();
            services.AddSingleton<TimeProvider>(Time);
        });
    }
}
