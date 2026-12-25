using System.Net;
using System.Net.Http.Json;
using Microsoft.EntityFrameworkCore;
using Sahod.Api.Features.Employees;
using Sahod.Api.Features.PayRuns;
using Sahod.Api.Features.Timesheets;
using Sahod.Domain.PayRuns;
using Sahod.IntegrationTests.Infrastructure;

namespace Sahod.IntegrationTests;

/// <summary>
/// Pay runs through the API. The expected amounts are the hand-worked examples of the calculator's unit tests:
/// ₱26,100 a month gives a daily rate of ₱1,200 and an hourly rate of ₱150.
/// </summary>
public sealed class PayRunTests(MySqlFixture mySql)
{
    private static readonly DateOnly June1 = new(2026, 6, 1);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Preparing_a_run_computes_and_stores_each_payslip()
    {
        await using var api = await TestApi.StartAsync(mySql);
        await api.CreateEmployeeAsync();

        var run = await api.PrepareAsync(June1);

        Assert.Equal(PayRunStatus.Draft, run.Status);
        Assert.Equal(new DateOnly(2026, 6, 15), run.PeriodEnd);
        Assert.Equal(5, run.RateTableIds.Count); // SSS, PhilHealth, Pag-IBIG, BIR semi-monthly and annual
        Assert.Equal(new PayRunTotals(1, 13_050m, 1_309.76m, 11_740.24m, 1_741.25m), run.Totals);

        var summary = Assert.Single(await (await api.Officer.GetAsync($"/api/pay-runs/{run.Id}/payslips", Ct)).ReadAsync<List<PayslipSummary>>());
        var payslip = await (await api.Officer.GetAsync($"/api/payslips/{summary.Id}", Ct)).ReadAsync<PayslipResponse>();
        Assert.Equal("Juan dela Cruz", payslip.EmployeeName);
        Assert.Equal(11_973.75m, payslip.TaxablePay);
        Assert.Equal(
            ["BASIC", "SSS_EE", "PHIC_EE", "HDMF_EE", "TAX"],
            payslip.Lines.Where(l => !l.Code.EndsWith("_ER", StringComparison.Ordinal) && l.Code != "SSS_EC").Select(l => l.Code));
        Assert.Equal(233.51m, payslip.Lines.Single(l => l.Code == "TAX").Amount);
    }

    [Fact]
    public async Task A_correction_must_be_recomputed_before_the_run_can_be_approved()
    {
        await using var api = await TestApi.StartAsync(mySql);
        var employee = await api.CreateEmployeeAsync();
        var run = await api.PrepareAsync(June1);

        await api.Officer.PutAsJsonAsync($"/api/timesheets/{employee.Id}/2026-06-02", new TimesheetRequest(8, 2, 3), TestApi.Json, Ct);
        var stale = await api.Approver.PostAsync($"/api/pay-runs/{run.Id}/approve", null, Ct);
        Assert.Equal(HttpStatusCode.Conflict, stale.StatusCode);
        Assert.Contains("Recompute", (await stale.ReadJsonAsync()).GetProperty("detail").GetString());

        var recomputed = await (await api.Officer.PostAsync($"/api/pay-runs/{run.Id}/recompute", null, Ct)).ReadAsync<PayRunResponse>();
        Assert.Equal(13_470m, recomputed.Totals.Gross); // + overtime 375 + night differential 45

        var approved = await api.Approver.PostAsync($"/api/pay-runs/{run.Id}/approve", null, Ct);
        Assert.Equal(HttpStatusCode.OK, approved.StatusCode);
        Assert.Equal(PayRunStatus.Approved, (await approved.ReadAsync<PayRunResponse>()).Status);
    }

    [Fact]
    public async Task An_approved_run_cannot_be_approved_again_recomputed_or_discarded()
    {
        await using var api = await TestApi.StartAsync(mySql);
        await api.CreateEmployeeAsync();
        var run = await api.PrepareAsync(June1);
        (await api.Approver.PostAsync($"/api/pay-runs/{run.Id}/approve", null, Ct)).EnsureSuccessStatusCode();

        Assert.Equal(HttpStatusCode.Conflict, (await api.Approver.PostAsync($"/api/pay-runs/{run.Id}/approve", null, Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await api.Officer.PostAsync($"/api/pay-runs/{run.Id}/recompute", null, Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await api.Officer.DeleteAsync($"/api/pay-runs/{run.Id}", Ct)).StatusCode);
    }

    [Fact]
    public async Task Each_role_can_do_only_its_part()
    {
        await using var api = await TestApi.StartAsync(mySql);
        await api.CreateEmployeeAsync();
        var run = await api.PrepareAsync(June1);

        Assert.Equal(HttpStatusCode.Forbidden, (await api.Officer.PostAsync($"/api/pay-runs/{run.Id}/approve", null, Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden,
            (await api.Approver.PostAsJsonAsync("/api/pay-runs", new PreparePayRunRequest(new DateOnly(2026, 6, 16)), TestApi.Json, Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await api.Admin.GetAsync("/api/pay-runs", Ct)).StatusCode); // admins see no pay
        Assert.Equal(HttpStatusCode.OK, (await api.Approver.GetAsync($"/api/pay-runs/{run.Id}", Ct)).StatusCode);
    }

    [Fact]
    public async Task One_run_per_period_and_periods_start_on_the_1st_or_16th()
    {
        await using var api = await TestApi.StartAsync(mySql);
        await api.PrepareAsync(June1);

        var again = await api.Officer.PostAsJsonAsync("/api/pay-runs", new PreparePayRunRequest(June1), TestApi.Json, Ct);
        var odd = await api.Officer.PostAsJsonAsync("/api/pay-runs", new PreparePayRunRequest(new DateOnly(2026, 6, 2)), TestApi.Json, Ct);

        Assert.Equal(HttpStatusCode.Conflict, again.StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, odd.StatusCode);
    }

    private static async Task<PayslipResponse> PayslipOfAsync(TestApi api, Guid runId)
    {
        var id = Assert.Single(await (await api.Officer.GetAsync($"/api/pay-runs/{runId}/payslips", Ct)).ReadAsync<List<PayslipSummary>>()).Id;
        return await (await api.Officer.GetAsync($"/api/payslips/{id}", Ct)).ReadAsync<PayslipResponse>();
    }

    private static Task<HttpResponseMessage> EndAsync(TestApi api, Guid employeeId, DateOnly endedOn) =>
        api.Officer.PutAsJsonAsync($"/api/employees/{employeeId}",
            new UpdateEmployeeRequest("Juan dela Cruz", null, [DayOfWeek.Saturday, DayOfWeek.Sunday], endedOn), TestApi.Json, Ct);

    private static decimal Amount(PayslipResponse p, string code) => p.Lines.Single(l => l.Code == code).Amount;

    [Fact]
    public async Task A_joiner_is_paid_for_the_working_days_since_joining()
    {
        await using var api = await TestApi.StartAsync(mySql);
        await api.CreateEmployeeAsync(hiredOn: new DateOnly(2026, 6, 8));

        var run = await api.PrepareAsync(June1);
        var payslip = await PayslipOfAsync(api, run.Id);

        Assert.Empty(run.Exclusions);
        Assert.Equal(7_118.18m, Amount(payslip, "BASIC")); // 6 of 11 working days of 13,050
        Assert.Contains("joined 2026-06-08", payslip.Lines.Single(l => l.Code == "BASIC").Description);
    }

    [Fact]
    public async Task A_leaver_pays_a_month_of_contributions_on_what_they_earned()
    {
        await using var api = await TestApi.StartAsync(mySql);
        var employee = await api.CreateEmployeeAsync();
        (await EndAsync(api, employee.Id, new DateOnly(2026, 6, 10))).EnsureSuccessStatusCode();

        var payslip = await PayslipOfAsync(api, (await api.PrepareAsync(June1)).Id);

        // 8 of 11 working days: 9,490.91 is all they earn in June, so the whole month's contributions are on it:
        // SSS on an MSC of 9,500 (5% = 475), PhilHealth on its 10,000 floor (half of 500 = 250).
        Assert.Equal(9_490.91m, Amount(payslip, "BASIC"));
        Assert.Equal(475m, Amount(payslip, "SSS_EE"));
        Assert.Equal(250m, Amount(payslip, "PHIC_EE"));
    }

    [Fact]
    public async Task A_second_half_run_computed_before_the_first_is_approved_must_be_recomputed()
    {
        await using var api = await TestApi.StartAsync(mySql);
        await api.CreateEmployeeAsync();
        var first = await api.PrepareAsync(June1);
        var second = await api.PrepareAsync(new DateOnly(2026, 6, 16));
        (await api.Approver.PostAsync($"/api/pay-runs/{first.Id}/approve", null, Ct)).EnsureSuccessStatusCode();

        // The second run was computed without the first run's deductions: approving it as it is would be stale.
        Assert.Equal(HttpStatusCode.Conflict, (await api.Approver.PostAsync($"/api/pay-runs/{second.Id}/approve", null, Ct)).StatusCode);
        (await api.Officer.PostAsync($"/api/pay-runs/{second.Id}/recompute", null, Ct)).EnsureSuccessStatusCode();
        (await api.Approver.PostAsync($"/api/pay-runs/{second.Id}/approve", null, Ct)).EnsureSuccessStatusCode();
    }

    [Fact]
    public async Task A_leaver_set_after_the_first_run_is_approved_makes_the_month_add_up()
    {
        await using var api = await TestApi.StartAsync(mySql);
        var employee = await api.CreateEmployeeAsync();
        var first = await api.PrepareAsync(June1);
        (await api.Approver.PostAsync($"/api/pay-runs/{first.Id}/approve", null, Ct)).EnsureSuccessStatusCode();

        // The end date can't reach into the approved period, but after it is fine.
        Assert.Equal(HttpStatusCode.Conflict, (await EndAsync(api, employee.Id, new DateOnly(2026, 6, 10))).StatusCode);
        (await EndAsync(api, employee.Id, new DateOnly(2026, 6, 22))).EnsureSuccessStatusCode();

        var second = await PayslipOfAsync(api, (await api.PrepareAsync(new DateOnly(2026, 6, 16))).Id);
        var firstPayslip = await PayslipOfAsync(api, first.Id);

        // June earnings: 13,050 + 5 of 11 working days (5,931.82) = 18,981.82, an SSS MSC of 19,000: 950 a month.
        // The first run already deducted 650, so the second takes 300.
        Assert.Equal(5_931.82m, Amount(second, "BASIC"));
        Assert.Equal(300m, Amount(second, "SSS_EE"));
        Assert.Equal(950m, Amount(firstPayslip, "SSS_EE") + Amount(second, "SSS_EE"));
    }

    [Fact]
    public async Task A_discarded_draft_disappears_and_the_period_can_be_prepared_again()
    {
        await using var api = await TestApi.StartAsync(mySql);
        await api.CreateEmployeeAsync();
        var run = await api.PrepareAsync(June1);

        Assert.Equal(HttpStatusCode.NoContent, (await api.Officer.DeleteAsync($"/api/pay-runs/{run.Id}", Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await api.Officer.GetAsync($"/api/pay-runs/{run.Id}", Ct)).StatusCode);
        Assert.Equal(0, await api.Factory.QueryDbAsync(db => db.Payslips.CountAsync(Ct)));
        await api.PrepareAsync(June1);
    }

    [Fact]
    public async Task Every_pay_run_action_is_in_the_audit_trail()
    {
        await using var api = await TestApi.StartAsync(mySql);
        await api.CreateEmployeeAsync();
        var run = await api.PrepareAsync(June1);
        await api.Officer.PostAsync($"/api/pay-runs/{run.Id}/recompute", null, Ct);
        await api.Approver.PostAsync($"/api/pay-runs/{run.Id}/approve", null, Ct);

        var actions = await api.Factory.QueryDbAsync(db =>
            db.AuditEntries.Where(a => a.Entity == "PayRun").OrderBy(a => a.Id).Select(a => a.Action).ToListAsync(Ct));
        Assert.Equal(["PayRunPrepared", "PayRunRecomputed", "PayRunApproved"], actions);
    }

    [Fact]
    public async Task A_run_uses_the_salary_on_the_periods_first_day()
    {
        await using var api = await TestApi.StartAsync(mySql);
        var employee = await api.CreateEmployeeAsync();
        (await api.Officer.PostAsJsonAsync($"/api/employees/{employee.Id}/salaries", new AddSalaryRequest(new DateOnly(2026, 6, 16), 30_000m), TestApi.Json, Ct))
            .EnsureSuccessStatusCode();

        var first = await api.PrepareAsync(June1);
        var second = await api.PrepareAsync(new DateOnly(2026, 6, 16));

        Assert.Equal(13_050m, first.Totals.Gross);
        Assert.Equal(15_000m, second.Totals.Gross);
    }
}
