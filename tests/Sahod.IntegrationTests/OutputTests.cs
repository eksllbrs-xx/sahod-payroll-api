using System.Net;
using System.Net.Http.Json;
using Sahod.Api.Features.Employees;
using Sahod.Api.Features.PayRuns;
using Sahod.Api.Features.Payslips;
using Sahod.Api.Features.Reports;
using Sahod.Domain.Users;
using Sahod.IntegrationTests.Infrastructure;

namespace Sahod.IntegrationTests;

/// <summary>Payslips for employees, the PDF, the register and the remittance report (FR-13 to FR-16).</summary>
public sealed class OutputTests(MySqlFixture mySql)
{
    private static readonly DateOnly June1 = new(2026, 6, 1);
    private static readonly DateOnly June16 = new(2026, 6, 16);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static async Task<PayRunResponse> ApprovedAsync(TestApi api, DateOnly periodStart)
    {
        var run = await api.PrepareAsync(periodStart);
        (await api.Approver.PostAsync($"/api/pay-runs/{run.Id}/approve", null, Ct)).EnsureSuccessStatusCode();
        return run;
    }

    private static async Task<Guid> PayslipIdAsync(TestApi api, Guid runId, string employeeNo) =>
        (await (await api.Officer.GetAsync($"/api/pay-runs/{runId}/payslips", Ct)).ReadAsync<List<PayslipSummary>>())
        .Single(p => p.EmployeeNo == employeeNo).Id;

    [Fact]
    public async Task An_employee_sees_only_their_own_approved_payslips()
    {
        await using var api = await TestApi.StartAsync(mySql);
        var juan = await api.CreateEmployeeAsync("E-0001");
        await api.CreateEmployeeAsync("E-0002");
        var employee = await api.CreateUserAndSignInAsync("juan@sahod.test", UserRole.Employee, juan.Id);
        var approved = await ApprovedAsync(api, June1);
        var draft = await api.PrepareAsync(June16);

        var mine = await (await employee.GetAsync("/api/me/payslips", Ct)).ReadAsync<List<MyPayslip>>();
        var own = await employee.GetAsync($"/api/payslips/{await PayslipIdAsync(api, approved.Id, "E-0001")}", Ct);
        var ownDraft = await employee.GetAsync($"/api/payslips/{await PayslipIdAsync(api, draft.Id, "E-0001")}", Ct);
        var someoneElses = await employee.GetAsync($"/api/payslips/{await PayslipIdAsync(api, approved.Id, "E-0002")}", Ct);

        Assert.Equal(June1, Assert.Single(mine).PeriodStart);
        Assert.Equal(HttpStatusCode.OK, own.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, ownDraft.StatusCode);      // not until approved
        Assert.Equal(HttpStatusCode.NotFound, someoneElses.StatusCode); // no hint that it exists
        Assert.Equal(HttpStatusCode.Forbidden, (await employee.GetAsync($"/api/pay-runs/{approved.Id}/register.csv", Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await employee.GetAsync("/api/pay-runs", Ct)).StatusCode);
    }

    [Fact]
    public async Task Administrators_see_no_payslips()
    {
        await using var api = await TestApi.StartAsync(mySql);
        await api.CreateEmployeeAsync();
        var run = await ApprovedAsync(api, June1);
        var id = await PayslipIdAsync(api, run.Id, "E-0001");

        Assert.Equal(HttpStatusCode.Forbidden, (await api.Admin.GetAsync($"/api/payslips/{id}", Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await api.Admin.GetAsync($"/api/payslips/{id}.pdf", Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await api.Admin.GetAsync("/api/me/payslips", Ct)).StatusCode);
    }

    [Fact]
    public async Task A_payslip_downloads_as_a_pdf()
    {
        await using var api = await TestApi.StartAsync(mySql);
        var juan = await api.CreateEmployeeAsync();
        var employee = await api.CreateUserAndSignInAsync("juan@sahod.test", UserRole.Employee, juan.Id);
        var run = await ApprovedAsync(api, June1);
        var id = await PayslipIdAsync(api, run.Id, "E-0001");

        var response = await employee.GetAsync($"/api/payslips/{id}.pdf", Ct);
        var bytes = await response.Content.ReadAsByteArrayAsync(Ct);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("application/pdf", response.Content.Headers.ContentType?.MediaType);
        Assert.Equal("payslip-E-0001-2026-06-01.pdf", response.Content.Headers.ContentDisposition?.FileNameStar);
        Assert.Equal("%PDF-"u8.ToArray(), bytes[..5]);
    }

    [Fact]
    public async Task The_register_has_a_row_per_payslip_and_a_totals_row()
    {
        await using var api = await TestApi.StartAsync(mySql);
        await api.CreateEmployeeAsync("E-0001");
        // A name that a spreadsheet would run as a formula.
        (await api.Officer.PostAsJsonAsync("/api/employees",
            new CreateEmployeeRequest("E-0002", "=HYPERLINK(\"http://x\",\"y\")", null, new DateOnly(2026, 1, 5), 26_100m, null), TestApi.Json, Ct))
            .EnsureSuccessStatusCode();
        var run = await api.PrepareAsync(June1);

        var response = await api.Officer.GetAsync($"/api/pay-runs/{run.Id}/register.csv", Ct);
        var lines = (await response.Content.ReadAsStringAsync(Ct)).Split("\r\n", StringSplitOptions.RemoveEmptyEntries);

        Assert.Equal("text/csv", response.Content.Headers.ContentType?.MediaType);
        Assert.Equal(
            "employee_no,employee_name,monthly_basic,basic,sss_ee,phic_ee,hdmf_ee,tax,sss_er,sss_ec,phic_er,hdmf_er,gross,deductions,net,employer_contributions",
            lines[0]);
        Assert.Equal("E-0001,Juan dela Cruz,26100.00,13050.00,650.00,326.25,100.00,233.51,1300.00,15.00,326.25,100.00,13050.00,1309.76,11740.24,1741.25", lines[1]);
        Assert.StartsWith("E-0002,\"'=HYPERLINK(\"\"http://x\"\",\"\"y\"\")\",", lines[2], StringComparison.Ordinal);
        Assert.Equal("TOTAL,2 payslips,,26100.00,1300.00,652.50,200.00,467.02,2600.00,30.00,652.50,200.00,26100.00,2619.52,23480.48,3482.50", lines[3]);
    }

    [Fact]
    public async Task Register_columns_go_earnings_then_deductions_then_employer_shares()
    {
        await using var api = await TestApi.StartAsync(mySql);
        var employee = await api.CreateEmployeeAsync();
        await api.Officer.PutAsJsonAsync($"/api/timesheets/{employee.Id}/2026-06-02",
            new Sahod.Api.Features.Timesheets.TimesheetRequest(8, 2, 3), TestApi.Json, Ct);
        await api.Officer.PutAsJsonAsync($"/api/timesheets/{employee.Id}/2026-06-03",
            new Sahod.Api.Features.Timesheets.TimesheetRequest(0, Absent: true), TestApi.Json, Ct);
        var run = await api.PrepareAsync(June1);

        var csv = await (await api.Officer.GetAsync($"/api/pay-runs/{run.Id}/register.csv", Ct)).Content.ReadAsStringAsync(Ct);

        Assert.StartsWith(
            "employee_no,employee_name,monthly_basic,basic,absence,night_ordinary,ot_ordinary,sss_ee,phic_ee,hdmf_ee,tax,sss_er,",
            csv, StringComparison.Ordinal);
        Assert.Contains("TOTAL,1 payslip,", csv, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Remittances_need_both_runs_of_the_month_and_add_them_up()
    {
        await using var api = await TestApi.StartAsync(mySql);
        await api.CreateEmployeeAsync();
        await ApprovedAsync(api, June1);

        var halfMonth = await api.Officer.GetAsync("/api/reports/remittances/2026/6.csv", Ct);
        Assert.Equal(HttpStatusCode.Conflict, halfMonth.StatusCode);

        await ApprovedAsync(api, June16);
        var lines = (await (await api.Officer.GetAsync("/api/reports/remittances/2026/6.csv", Ct)).Content.ReadAsStringAsync(Ct))
            .Split("\r\n", StringSplitOptions.RemoveEmptyEntries);

        Assert.Equal("employee_no,employee_name,sss_ee,sss_er,sss_ec,phic_ee,phic_er,hdmf_ee,hdmf_er,total", lines[0]);
        // A month of contributions on 26,100: SSS on an MSC of 26,000, PhilHealth 5% shared equally, Pag-IBIG capped.
        Assert.Equal("E-0001,Juan dela Cruz,1300.00,2600.00,30.00,652.50,652.50,200.00,200.00,5635.00", lines[1]);
        Assert.Equal("TOTAL,,1300.00,2600.00,30.00,652.50,652.50,200.00,200.00,5635.00", lines[2]);
    }

    [Fact]
    public async Task The_second_December_run_pays_13th_month_pay_from_the_approved_runs()
    {
        await using var api = await TestApi.StartAsync(mySql);
        await api.CreateEmployeeAsync(hiredOn: new DateOnly(2026, 11, 1));
        await ApprovedAsync(api, new DateOnly(2026, 11, 1));
        await ApprovedAsync(api, new DateOnly(2026, 11, 16));
        var december1 = await api.PrepareAsync(new DateOnly(2026, 12, 1));

        var tooEarly = await api.Officer.PostAsJsonAsync("/api/pay-runs", new PreparePayRunRequest(new DateOnly(2026, 12, 16)), TestApi.Json, Ct);
        Assert.Equal(HttpStatusCode.Conflict, tooEarly.StatusCode);
        Assert.Contains("still a draft", (await tooEarly.ReadJsonAsync()).GetProperty("detail").GetString());
        Assert.Equal(3, (await (await api.Officer.GetAsync("/api/pay-runs", Ct)).ReadAsync<List<PayRunResponse>>()).Count); // nothing left behind

        (await api.Approver.PostAsync($"/api/pay-runs/{december1.Id}/approve", null, Ct)).EnsureSuccessStatusCode();
        var december16 = await api.PrepareAsync(new DateOnly(2026, 12, 16));
        var payslip = await (await api.Officer.GetAsync($"/api/payslips/{await PayslipIdAsync(api, december16.Id, "E-0001")}", Ct))
            .ReadAsync<PayslipResponse>();

        // Four runs of 13,050 (three approved and this one): 52,200 for the year, a twelfth is 4,350, all tax-free.
        Assert.Equal(4_350m, payslip.Lines.Single(l => l.Code == "THIRTEENTH").Amount);
        Assert.Equal(13_050m + 4_350m, payslip.Gross);
        Assert.Equal(11_973.75m, payslip.TaxablePay);
    }
}
