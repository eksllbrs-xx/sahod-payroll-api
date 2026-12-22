using MySql.Data.MySqlClient;
using Testcontainers.MySql;

[assembly: AssemblyFixture(typeof(Sahod.IntegrationTests.Infrastructure.MySqlFixture))]

namespace Sahod.IntegrationTests.Infrastructure;

/// <summary>
/// Starts one real MySQL server in Docker for the whole test run, so integration tests exercise the same
/// database engine as production. Each test app gets its own fresh database on that server.
/// </summary>
public sealed class MySqlFixture : IAsyncLifetime
{
    private readonly MySqlContainer _container = new MySqlBuilder("mysql:8.4")
        .WithUsername("root") // root may create a separate database per test app
        .Build();

    /// <summary>Connection string for a brand-new, uniquely named database.</summary>
    public string NewDatabaseConnectionString() =>
        new MySqlConnectionStringBuilder(_container.GetConnectionString())
        {
            Database = $"sahod_{Guid.NewGuid():N}",
            // MySql.Data shares TLS state between connections without locking, which can fail when a test
            // opens many at once (seen in OrderFlow's CI). The test container is local, so TLS adds nothing here.
            SslMode = MySqlSslMode.Disabled,
        }.ConnectionString;

    public ValueTask InitializeAsync() => new(_container.StartAsync());

    public ValueTask DisposeAsync() => _container.DisposeAsync();
}
