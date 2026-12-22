using System.Net;
using System.Text.Json;
using Sahod.Api.Features.PayRuns;
using Sahod.Api.Features.RateTables;
using Sahod.Domain.Rates;
using Sahod.IntegrationTests.Infrastructure;

namespace Sahod.IntegrationTests;

public sealed class RateTableTests(MySqlFixture mySql)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task A_new_installation_has_the_published_tables()
    {
        await using var api = await TestApi.StartAsync(mySql);

        var tables = await (await api.Officer.GetAsync("/api/rate-tables", Ct)).ReadAsync<List<RateTableResponse>>();

        Assert.Equal(Enum.GetValues<RateTableKind>(), tables.Select(t => t.Kind));
        Assert.Equal(0.05m, tables.Single(t => t.Kind == RateTableKind.PhilHealth).Table.GetProperty("rate").GetDecimal());
    }

    [Fact]
    public async Task A_run_uses_the_version_in_effect_and_records_it()
    {
        await using var api = await TestApi.StartAsync(mySql);
        await api.CreateEmployeeAsync();
        var added = await (await ApprovedPeriodTests.PostPhilHealthAsync(api, "2027-01-01", 0.06m)).ReadAsync<RateTableResponse>();

        var december = await api.PrepareAsync(new DateOnly(2026, 12, 16));
        var january = await api.PrepareAsync(new DateOnly(2027, 1, 1));

        Assert.DoesNotContain(added.Id, december.RateTableIds);
        Assert.Contains(added.Id, january.RateTableIds);
        var payslipId = (await (await api.Officer.GetAsync($"/api/pay-runs/{january.Id}/payslips", Ct)).ReadAsync<List<PayslipSummary>>())[0].Id;
        var payslip = await (await api.Officer.GetAsync($"/api/payslips/{payslipId}", Ct)).ReadAsync<PayslipResponse>();
        Assert.Equal(391.50m, payslip.Lines.Single(l => l.Code == "PHIC_EE").Amount); // half of 6% × 26,100, split equally
    }

    [Fact]
    public async Task Versions_are_validated_unique_and_added_only_by_an_admin()
    {
        await using var api = await TestApi.StartAsync(mySql);

        Assert.Equal(HttpStatusCode.BadRequest, (await ApprovedPeriodTests.PostPhilHealthAsync(api, "2027-01-01", 1.5m)).StatusCode);
        Assert.Equal(HttpStatusCode.Created, (await ApprovedPeriodTests.PostPhilHealthAsync(api, "2027-01-01", 0.05m)).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await ApprovedPeriodTests.PostPhilHealthAsync(api, "2027-01-01", 0.05m)).StatusCode);

        var table = JsonSerializer.SerializeToElement(new { effectiveFrom = "2028-01-01", rate = 0.05m, incomeFloor = 10_000m, incomeCeiling = 100_000m });
        var byOfficer = await api.Officer.PostAsync("/api/rate-tables",
            System.Net.Http.Json.JsonContent.Create(new AddRateTableRequest(RateTableKind.PhilHealth, table), options: TestApi.Json), Ct);
        Assert.Equal(HttpStatusCode.Forbidden, byOfficer.StatusCode);
    }
}
