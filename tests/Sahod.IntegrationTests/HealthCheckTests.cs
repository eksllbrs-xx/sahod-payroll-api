using System.Net;
using System.Net.Http.Json;
using Microsoft.AspNetCore.Mvc;
using Sahod.IntegrationTests.Infrastructure;

namespace Sahod.IntegrationTests;

public sealed class HealthCheckTests(MySqlFixture mySql) : IDisposable
{
    private readonly SahodApiFactory _factory = new(mySql);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Theory]
    [InlineData("/health")]
    [InlineData("/health/ready")] // reaches MySQL
    public async Task Health_endpoints_report_healthy(string path)
    {
        var response = await _factory.CreateClient().GetAsync(path, Ct);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("Healthy", await response.Content.ReadAsStringAsync(Ct));
    }

    [Fact]
    public async Task Unknown_route_returns_problem_details()
    {
        var response = await _factory.CreateClient().GetAsync("/does-not-exist", Ct);

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
        Assert.Equal(404, (await response.Content.ReadFromJsonAsync<ProblemDetails>(Ct))?.Status);
    }

    public void Dispose() => _factory.Dispose();
}
