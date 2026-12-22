using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;

namespace Sahod.IntegrationTests.Infrastructure;

/// <summary>Boots the real Sahod.Api in memory against its own fresh MySQL database.</summary>
public sealed class SahodApiFactory(MySqlFixture mySql) : WebApplicationFactory<Program>
{
    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseEnvironment("Testing");
        builder.UseSetting("ConnectionStrings:SahodDb", mySql.NewDatabaseConnectionString());
        builder.UseSetting("Database:MigrateOnStartup", "true");
    }
}
