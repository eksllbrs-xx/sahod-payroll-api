using System.Net;
using System.Net.Http.Json;
using Sahod.Api.Features.Employees;
using Sahod.Api.Features.PayRuns;
using Sahod.Api.Features.TaxSummaries;
using Sahod.Domain.Users;
using Sahod.IntegrationTests.Infrastructure;

namespace Sahod.IntegrationTests;

/// <summary>The year-end tax adjustment and the year's tax summaries (ADR-012).</summary>
public sealed class YearEndTaxTests(MySqlFixture mySql)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static async Task<PayRunResponse> ApprovedAsync(TestApi api, DateOnly periodStart)
    {
        var run = await api.PrepareAsync(periodStart);
        (await api.Approver.PostAsync($"/api/pay-runs/{run.Id}/approve", null, Ct)).EnsureSuccessStatusCode();
        return run;
    }

    private static async Task<PayslipResponse> PayslipOfAsync(TestApi api, Guid runId)
    {
        var id = Assert.Single(await (await api.Officer.GetAsync($"/api/pay-runs/{runId}/payslips", Ct)).ReadAsync<List<PayslipSummary>>()).Id;
        return await (await api.Officer.GetAsync($"/api/payslips/{id}", Ct)).ReadAsync<PayslipResponse>();
    }

    private static decimal Tax(PayslipResponse p) => p.Lines.Single(l => l.Code == "TAX").Amount;

    private static Task<HttpResponseMessage> EndAsync(TestApi api, Guid employeeId, DateOnly endedOn) =>
        api.Officer.PutAsJsonAsync($"/api/employees/{employeeId}",
            new UpdateEmployeeRequest("Juan dela Cruz", null, [DayOfWeek.Saturday, DayOfWeek.Sunday], endedOn), TestApi.Json, Ct);

    [Fact]
    public async Task A_November_joiner_gets_back_in_December_what_was_withheld()
    {
        await using var api = await TestApi.StartAsync(mySql);
        var juan = await api.CreateEmployeeAsync(hiredOn: new DateOnly(2026, 11, 1));
        foreach (var start in new DateOnly[] { new(2026, 11, 1), new(2026, 11, 16), new(2026, 12, 1) })
        {
            Assert.Equal(233.51m, Tax(await PayslipOfAsync(api, (await ApprovedAsync(api, start)).Id))); // 15% of 11,973.75 − 10,417
        }

        var summaryUrl = $"/api/employees/{juan.Id}/tax-summary/2026";
        Assert.Equal(HttpStatusCode.Conflict, (await api.Officer.GetAsync(summaryUrl, Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await api.Officer.GetAsync("/api/reports/annual-tax/2026.csv", Ct)).StatusCode);

        // Four runs of 11,973.75 taxable is 47,895.00 for the year, under 250,000: no tax, so the 700.53 comes back.
        var december = await ApprovedAsync(api, new DateOnly(2026, 12, 16));
        var payslip = await PayslipOfAsync(api, december.Id);
        Assert.Equal(-700.53m, Tax(payslip));
        Assert.Equal(4_350m, payslip.Lines.Single(l => l.Code == "THIRTEENTH").Amount); // 52,200 / 12

        var summary = await (await api.Officer.GetAsync(summaryUrl, Ct)).ReadAsync<TaxSummary>();
        Assert.Equal(new DateOnly(2026, 11, 1), summary.From);
        Assert.Equal(new DateOnly(2026, 12, 31), summary.To);
        Assert.Equal(56_550m, summary.GrossCompensation);   // 4 × 13,050 + 4,350
        Assert.Equal(4_350m, summary.NonTaxableBenefits);
        Assert.Equal(4_305m, summary.MandatoryContributions); // 4 × (650 + 326.25 + 100)
        Assert.Equal(47_895m, summary.TaxableCompensation);
        Assert.Equal(0m, summary.TaxDue);
        Assert.Equal(0m, summary.TaxWithheld);
        Assert.True(summary.YearEndAdjusted);

        var self = await api.CreateUserAndSignInAsync("juan@sahod.test", UserRole.Employee, juan.Id);
        Assert.Equal(summary, await (await self.GetAsync("/api/me/tax-summary/2026", Ct)).ReadAsync<TaxSummary>());
        Assert.Equal(HttpStatusCode.NotFound, (await self.GetAsync("/api/me/tax-summary/2025", Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await self.GetAsync(summaryUrl, Ct)).StatusCode);

        var csv = await (await api.Officer.GetAsync("/api/reports/annual-tax/2026.csv", Ct)).Content.ReadAsStringAsync(Ct);
        Assert.Contains("E-0001,Juan dela Cruz,2026-11-01,2026-12-31,56550.00,4350.00,4305.00,47895.00,0.00,0.00,yes", csv);
    }

    [Fact]
    public async Task A_leaver_is_adjusted_in_the_run_in_which_they_leave()
    {
        await using var api = await TestApi.StartAsync(mySql);
        var juan = await api.CreateEmployeeAsync(hiredOn: new DateOnly(2026, 6, 1));
        await ApprovedAsync(api, new DateOnly(2026, 6, 1));
        (await EndAsync(api, juan.Id, new DateOnly(2026, 6, 25))).EnsureSuccessStatusCode();
        var summaryUrl = $"/api/employees/{juan.Id}/tax-summary/2026";
        Assert.Equal(HttpStatusCode.Conflict, (await api.Officer.GetAsync(summaryUrl, Ct)).StatusCode);

        var last = await ApprovedAsync(api, new DateOnly(2026, 6, 16));

        Assert.Equal(-233.51m, Tax(await PayslipOfAsync(api, last.Id))); // the year's taxable pay is far under 250,000
        var summary = await (await api.Officer.GetAsync(summaryUrl, Ct)).ReadAsync<TaxSummary>();
        Assert.True(summary.YearEndAdjusted);
        Assert.Equal(0m, summary.TaxWithheld);
        Assert.Equal(new DateOnly(2026, 6, 30), summary.To);
    }

    [Fact]
    public async Task An_end_date_on_the_last_day_of_an_approved_period_is_refused()
    {
        // That run took half the month's contributions and made no year-end adjustment; ending there would leave both short.
        await using var api = await TestApi.StartAsync(mySql);
        var juan = await api.CreateEmployeeAsync();
        await ApprovedAsync(api, new DateOnly(2026, 6, 1));

        Assert.Equal(HttpStatusCode.Conflict, (await EndAsync(api, juan.Id, new DateOnly(2026, 6, 15))).StatusCode);
        (await EndAsync(api, juan.Id, new DateOnly(2026, 6, 16))).EnsureSuccessStatusCode();
    }
}
