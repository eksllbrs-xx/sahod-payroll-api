using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Sahod.Api.Features.Employees;
using Sahod.Api.Features.Holidays;
using Sahod.Api.Features.PayRuns;
using Sahod.Api.Features.RateTables;
using Sahod.Api.Features.Timesheets;
using Sahod.Domain.Calendar;
using Sahod.Domain.Rates;
using Sahod.IntegrationTests.Infrastructure;

namespace Sahod.IntegrationTests;

/// <summary>Once 1–15 June is approved, nothing it was computed from can change (FR-10, FR-11, ADR-004).</summary>
public sealed class ApprovedPeriodTests(MySqlFixture mySql)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static async Task<(TestApi Api, Guid EmployeeId, PayRunResponse Run)> ApprovedJuneAsync(MySqlFixture mySql)
    {
        var api = await TestApi.StartAsync(mySql);
        await api.Officer.PutAsJsonAsync("/api/holidays/2026",
            new[] { new HolidayDto(new DateOnly(2026, 6, 12), HolidayKind.Regular, "Independence Day") }, TestApi.Json, Ct);
        var employee = await api.CreateEmployeeAsync();
        await api.Officer.PutAsJsonAsync($"/api/timesheets/{employee.Id}/2026-06-02", new TimesheetRequest(8, 1), TestApi.Json, Ct);
        var run = await api.PrepareAsync(new DateOnly(2026, 6, 1));
        (await api.Approver.PostAsync($"/api/pay-runs/{run.Id}/approve", null, Ct)).EnsureSuccessStatusCode();
        return (api, employee.Id, run);
    }

    [Fact]
    public async Task Timesheets_in_the_period_are_closed_and_later_ones_are_open()
    {
        var (api, id, _) = await ApprovedJuneAsync(mySql);
        await using var _ = api;

        var edit = await api.Officer.PutAsJsonAsync($"/api/timesheets/{id}/2026-06-02", new TimesheetRequest(8, 3), TestApi.Json, Ct);
        var delete = await api.Officer.DeleteAsync($"/api/timesheets/{id}/2026-06-02", Ct);
        var later = await api.Officer.PutAsJsonAsync($"/api/timesheets/{id}/2026-06-16", new TimesheetRequest(8, 1), TestApi.Json, Ct);

        Assert.Equal(HttpStatusCode.Conflict, edit.StatusCode);
        Assert.Contains("approved", (await edit.ReadJsonAsync()).GetProperty("detail").GetString());
        Assert.Equal(HttpStatusCode.Conflict, delete.StatusCode);
        Assert.Equal(HttpStatusCode.OK, later.StatusCode);
    }

    [Fact]
    public async Task An_import_that_touches_the_period_saves_nothing()
    {
        var (api, _, _) = await ApprovedJuneAsync(mySql);
        await using var __ = api;
        var csv = "employee_no,date,regular_hours,overtime_hours,night_hours,absent\nE-0001,2026-06-16,8,0,0,\nE-0001,2026-06-03,8,0,0,\n";

        var response = await api.Officer.PostAsync("/api/timesheets/import", new StringContent(csv, Encoding.UTF8, "text/csv"), Ct);

        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        Assert.Equal(1, await api.Factory.QueryDbAsync(db => db.TimesheetEntries.CountAsync(Ct))); // only the 2 June entry
    }

    [Fact]
    public async Task A_salary_change_cannot_reach_back_into_the_period()
    {
        var (api, id, _) = await ApprovedJuneAsync(mySql);
        await using var _ = api;

        var back = await api.Officer.PostAsJsonAsync($"/api/employees/{id}/salaries", new AddSalaryRequest(new DateOnly(2026, 6, 1), 30_000m), TestApi.Json, Ct);
        var after = await api.Officer.PostAsJsonAsync($"/api/employees/{id}/salaries", new AddSalaryRequest(new DateOnly(2026, 6, 16), 30_000m), TestApi.Json, Ct);

        Assert.Equal(HttpStatusCode.Conflict, back.StatusCode);
        Assert.Equal(HttpStatusCode.Created, after.StatusCode);
    }

    [Fact]
    public async Task Holidays_inside_the_period_stay_and_the_rest_of_the_year_can_change()
    {
        var (api, _, _) = await ApprovedJuneAsync(mySql);
        await using var _ = api;
        var independenceDay = new HolidayDto(new DateOnly(2026, 6, 12), HolidayKind.Regular, "Independence Day");
        var christmas = new HolidayDto(new DateOnly(2026, 12, 25), HolidayKind.Regular, "Christmas Day");

        var removesJune = await api.Officer.PutAsJsonAsync("/api/holidays/2026", new[] { christmas }, TestApi.Json, Ct);
        var keepsJune = await api.Officer.PutAsJsonAsync("/api/holidays/2026", new[] { independenceDay, christmas }, TestApi.Json, Ct);

        Assert.Equal(HttpStatusCode.Conflict, removesJune.StatusCode);
        Assert.Equal(HttpStatusCode.OK, keepsJune.StatusCode);
    }

    [Fact]
    public async Task A_rate_table_cannot_start_inside_or_before_an_approved_period()
    {
        var (api, _, _) = await ApprovedJuneAsync(mySql);
        await using var _ = api;

        Assert.Equal(HttpStatusCode.Conflict, (await PostPhilHealthAsync(api, "2026-06-01", 0.05m)).StatusCode);
        Assert.Equal(HttpStatusCode.Created, (await PostPhilHealthAsync(api, "2026-06-16", 0.05m)).StatusCode);
    }

    internal static Task<HttpResponseMessage> PostPhilHealthAsync(TestApi api, string effectiveFrom, decimal rate)
    {
        var table = JsonSerializer.SerializeToElement(new { effectiveFrom, rate, incomeFloor = 10_000m, incomeCeiling = 100_000m });
        return api.Admin.PostAsJsonAsync("/api/rate-tables", new AddRateTableRequest(RateTableKind.PhilHealth, table), TestApi.Json, Ct);
    }

    [Fact]
    public async Task The_database_itself_refuses_changes_to_an_approved_run()
    {
        var (api, _, run) = await ApprovedJuneAsync(mySql);
        await using var _ = api;

        async Task<string> Refused(FormattableString sql) =>
            (await Assert.ThrowsAnyAsync<Exception>(() => api.Factory.QueryDbAsync(db => db.Database.ExecuteSqlAsync(sql, Ct)))).Message;

        Assert.Contains("read-only", await Refused($"UPDATE payslips SET Net = Net + 1000, Gross = Gross + 1000 WHERE PayRunId = {run.Id}"));
        Assert.Contains("read-only", await Refused($"DELETE FROM payslip_lines WHERE PayslipId IN (SELECT Id FROM payslips WHERE PayRunId = {run.Id})"));
        Assert.Contains("read-only", await Refused($"UPDATE payslip_lines SET Amount = 0 WHERE PayslipId IN (SELECT Id FROM payslips WHERE PayRunId = {run.Id})"));
        Assert.Contains("read-only", await Refused($"DELETE FROM pay_run_rate_tables WHERE PayRunId = {run.Id}"));
        Assert.Contains("read-only", await Refused($"UPDATE pay_runs SET Status = 'Draft', ApprovedBy = NULL, ApprovedUtc = NULL WHERE Id = {run.Id}"));
        Assert.Contains("can't be deleted", await Refused($"DELETE FROM pay_runs WHERE Id = {run.Id}"));
        Assert.Contains("can't be changed", await Refused($"UPDATE rate_tables SET Json = '{{}}'"));
        Assert.Contains("can't be deleted", await Refused($"DELETE FROM rate_tables"));

        var net = await api.Factory.QueryDbAsync(db => db.Payslips.Where(p => p.PayRunId == run.Id).Select(p => p.Net).SingleAsync(Ct));
        Assert.Equal(run.Totals.Net, net);
    }

    [Fact]
    public async Task The_database_refuses_an_approval_by_the_preparer()
    {
        await using var api = await TestApi.StartAsync(mySql);
        var run = await api.PrepareAsync(new DateOnly(2026, 6, 1));

        var error = await Assert.ThrowsAnyAsync<Exception>(() => api.Factory.QueryDbAsync(db => db.Database.ExecuteSqlAsync(
            $"UPDATE pay_runs SET Status = 'Approved', ApprovedBy = PreparedBy, ApprovedUtc = UTC_TIMESTAMP() WHERE Id = {run.Id}", Ct)));

        Assert.Contains("CK_pay_runs_second_person", error.Message);
    }
}
