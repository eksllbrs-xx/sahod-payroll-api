using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Sahod.Api.Features.RateTables;
using Sahod.Api.Infrastructure.Auth;
using Sahod.Domain.Users;

namespace Sahod.Api.Data;

/// <summary>
/// Runs before the server starts listening: applies EF Core migrations when enabled, and creates the first
/// administrator from configuration if it does not exist. Every other account is created by an administrator.
/// </summary>
public sealed partial class DatabaseInitializer(
    IServiceProvider services,
    IConfiguration configuration,
    TimeProvider time,
    ILogger<DatabaseInitializer> logger) : IHostedService
{
    public async Task StartAsync(CancellationToken cancellationToken)
    {
        await using var scope = services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<SahodDbContext>();

        if (configuration.GetValue<bool>("Database:MigrateOnStartup"))
        {
            await db.Database.MigrateAsync(cancellationToken);
            LogMigrated(logger);
        }

        // A new installation starts with the published rates (docs/requirements.md §6).
        // Seed each kind of rate table that has no version yet, so a kind added in a later release
        // (such as the annual income tax table) reaches existing installations too.
        var seeded = await db.RateTables.Select(r => r.Kind).Distinct().ToListAsync(cancellationToken);
        var missing = RateTableStore.Published().Where(t => !seeded.Contains(t.Kind)).ToList();
        if (missing.Count > 0)
        {
            var now = time.GetUtcNow().UtcDateTime;
            db.RateTables.AddRange(missing.Select(t =>
                new RateTableVersion(t.Kind, t.EffectiveFrom, RateTableStore.Serialize(t.Table), createdBy: null, now)));
            await db.SaveChangesAsync(cancellationToken);
        }

        var seed = scope.ServiceProvider.GetRequiredService<IOptions<SeedAdminOptions>>().Value;
        if (string.IsNullOrWhiteSpace(seed.Email) || string.IsNullOrWhiteSpace(seed.Password))
        {
            return;
        }

        var email = User.NormalizeEmail(seed.Email);
        if (await db.Users.AnyAsync(u => u.Email == email, cancellationToken))
        {
            return;
        }

        var admin = new User(email, seed.FullName, UserRole.Admin, time.GetUtcNow().UtcDateTime);
        admin.SetPasswordHash(scope.ServiceProvider.GetRequiredService<IPasswordHasher<User>>().HashPassword(admin, seed.Password));
        db.Users.Add(admin);
        await db.SaveChangesAsync(cancellationToken);
        LogSeededAdmin(logger, email);
    }

    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    [LoggerMessage(Level = LogLevel.Information, Message = "Database migrations applied")]
    private static partial void LogMigrated(ILogger logger);

    [LoggerMessage(Level = LogLevel.Information, Message = "Seeded administrator account {Email}")]
    private static partial void LogSeededAdmin(ILogger logger, string email);
}
