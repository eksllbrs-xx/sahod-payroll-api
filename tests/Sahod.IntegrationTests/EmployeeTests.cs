using System.Net;
using System.Net.Http.Json;
using Microsoft.EntityFrameworkCore;
using Sahod.Api.Features.Employees;
using Sahod.Domain.Users;
using Sahod.IntegrationTests.Infrastructure;

namespace Sahod.IntegrationTests;

public sealed class EmployeeTests(MySqlFixture mySql)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task A_new_employee_starts_with_a_salary_from_their_first_pay_period()
    {
        await using var api = await TestApi.StartAsync(mySql);

        var employee = await api.CreateEmployeeAsync(" e-0007 ", hiredOn: new DateOnly(2026, 6, 10), monthlyBasic: 25_000);

        Assert.Equal("E-0007", employee.EmployeeNo);
        Assert.Equal([DayOfWeek.Sunday, DayOfWeek.Saturday], employee.RestDays);
        var salary = Assert.Single(employee.Salaries);
        Assert.Equal(new DateOnly(2026, 6, 1), salary.EffectiveFrom);
        Assert.Equal(25_000m, salary.MonthlyBasic);
    }

    [Fact]
    public async Task Employee_numbers_are_unique()
    {
        await using var api = await TestApi.StartAsync(mySql);
        await api.CreateEmployeeAsync("E-0001");

        var request = new CreateEmployeeRequest("e-0001", "Someone Else", null, new DateOnly(2026, 1, 5), 20_000);
        var response = await api.Officer.PostAsJsonAsync("/api/employees", request, TestApi.Json, Ct);

        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
    }

    [Fact]
    public async Task Approvers_read_employees_but_cannot_change_them()
    {
        await using var api = await TestApi.StartAsync(mySql);
        var employee = await api.CreateEmployeeAsync();

        var list = await (await api.Approver.GetAsync("/api/employees", Ct)).ReadAsync<List<EmployeeResponse>>();
        var add = await api.Approver.PostAsJsonAsync($"/api/employees/{employee.Id}/salaries",
            new AddSalaryRequest(new DateOnly(2026, 7, 1), 99_000), TestApi.Json, Ct);

        Assert.Equal(employee.Id, Assert.Single(list).Id);
        Assert.Equal(HttpStatusCode.Forbidden, add.StatusCode);
    }

    [Fact]
    public async Task Admins_and_employees_see_no_pay_data()
    {
        await using var api = await TestApi.StartAsync(mySql);
        var employee = await api.CreateEmployeeAsync();
        var self = await api.CreateUserAndSignInAsync("juan@sahod.test", UserRole.Employee, employee.Id);

        Assert.Equal(HttpStatusCode.Forbidden, (await api.Admin.GetAsync("/api/employees", Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await self.GetAsync($"/api/employees/{employee.Id}", Ct)).StatusCode);
    }

    [Fact]
    public async Task A_raise_is_a_new_salary_and_history_is_kept_and_audited()
    {
        await using var api = await TestApi.StartAsync(mySql);
        var employee = await api.CreateEmployeeAsync();

        var raise = await api.Officer.PostAsJsonAsync($"/api/employees/{employee.Id}/salaries",
            new AddSalaryRequest(new DateOnly(2026, 7, 16), 28_000), TestApi.Json, Ct);
        var again = await api.Officer.PostAsJsonAsync($"/api/employees/{employee.Id}/salaries",
            new AddSalaryRequest(new DateOnly(2026, 7, 16), 29_000), TestApi.Json, Ct);
        var midPeriod = await api.Officer.PostAsJsonAsync($"/api/employees/{employee.Id}/salaries",
            new AddSalaryRequest(new DateOnly(2026, 8, 5), 29_000), TestApi.Json, Ct);

        Assert.Equal(HttpStatusCode.Created, raise.StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, again.StatusCode);
        Assert.Contains("can't be edited", (await again.ReadJsonAsync()).GetProperty("detail").GetString(), StringComparison.Ordinal);
        Assert.Equal(HttpStatusCode.BadRequest, midPeriod.StatusCode);

        var reloaded = await (await api.Officer.GetAsync($"/api/employees/{employee.Id}", Ct)).ReadAsync<EmployeeResponse>();
        Assert.Equal([26_100m, 28_000m], reloaded.Salaries.Select(s => s.MonthlyBasic));
        var audit = await api.Factory.QueryDbAsync(db =>
            db.AuditEntries.Where(a => a.EntityId == employee.Id.ToString() && a.Action == "SalaryAdded").CountAsync(Ct));
        Assert.Equal(2, audit);
    }

    [Fact]
    public async Task Rest_days_and_the_end_date_can_be_changed_and_leavers_are_hidden_by_default()
    {
        await using var api = await TestApi.StartAsync(mySql);
        var employee = await api.CreateEmployeeAsync();

        var update = new UpdateEmployeeRequest("Juan dela Cruz", null, [DayOfWeek.Sunday], new DateOnly(2026, 8, 31));
        var updated = await (await api.Officer.PutAsJsonAsync($"/api/employees/{employee.Id}", update, TestApi.Json, Ct)).ReadAsync<EmployeeResponse>();
        var current = await (await api.Officer.GetAsync("/api/employees", Ct)).ReadAsync<List<EmployeeResponse>>();
        var all = await (await api.Officer.GetAsync("/api/employees?includeEnded=true", Ct)).ReadAsync<List<EmployeeResponse>>();

        Assert.Equal([DayOfWeek.Sunday], updated.RestDays);
        Assert.Empty(current);
        Assert.Single(all);
    }

    [Theory]
    [InlineData("""{"fullName":"Juan","restDays":["Monday","Tuesday","Wednesday"]}""")]
    [InlineData("""{"fullName":"Juan","restDays":[]}""")]
    [InlineData("""{"fullName":"Juan","restDays":[9]}""")]
    [InlineData("""{"fullName":"Juan","restDays":["Sunday"],"endedOn":"2025-12-31"}""")]
    public async Task Refuses_impossible_employee_details(string json)
    {
        await using var api = await TestApi.StartAsync(mySql);
        var employee = await api.CreateEmployeeAsync();

        var response = await api.Officer.PutAsync($"/api/employees/{employee.Id}",
            new StringContent(json, System.Text.Encoding.UTF8, "application/json"), Ct);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }
}
