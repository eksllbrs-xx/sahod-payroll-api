using System.Net;
using System.Net.Http.Json;
using Microsoft.EntityFrameworkCore;
using Sahod.Api.Features.Auth;
using Sahod.Api.Features.Users;
using Sahod.Domain.Users;
using Sahod.IntegrationTests.Infrastructure;

namespace Sahod.IntegrationTests;

public sealed class UserTests(MySqlFixture mySql)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static CreateUserRequest Request(string email, UserRole role = UserRole.Approver, Guid? employeeId = null, string password = TestApi.Password) =>
        new(email, "Maria Santos", role, password, employeeId);

    [Fact]
    public async Task Only_an_admin_manages_accounts()
    {
        await using var api = await TestApi.StartAsync(mySql);

        Assert.Equal(HttpStatusCode.Forbidden, (await api.Officer.PostAsJsonAsync("/api/users", Request("x@sahod.test"), TestApi.Json, Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await api.Approver.GetAsync("/api/users", Ct)).StatusCode);
        var users = await (await api.Admin.GetAsync("/api/users", Ct)).ReadAsync<List<UserResponse>>();
        Assert.Equal(["admin@sahod.test", "approver@sahod.test", "officer@sahod.test"], users.Select(u => u.Email));
    }

    [Fact]
    public async Task An_email_can_have_only_one_account()
    {
        await using var api = await TestApi.StartAsync(mySql);

        var response = await api.Admin.PostAsJsonAsync("/api/users", Request("Officer@Sahod.test"), TestApi.Json, Ct);

        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
    }

    [Fact]
    public async Task Short_passwords_are_refused()
    {
        await using var api = await TestApi.StartAsync(mySql);

        var response = await api.Admin.PostAsJsonAsync("/api/users", Request("new@sahod.test", password: "short"), TestApi.Json, Ct);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.True((await response.ReadJsonAsync()).GetProperty("errors").TryGetProperty("Password", out _));
    }

    [Fact]
    public async Task An_employee_account_is_linked_to_exactly_one_employee()
    {
        await using var api = await TestApi.StartAsync(mySql);
        var employee = await api.CreateEmployeeAsync();

        var noLink = await api.Admin.PostAsJsonAsync("/api/users", Request("juan@sahod.test", UserRole.Employee), TestApi.Json, Ct);
        var linked = await api.Admin.PostAsJsonAsync("/api/users", Request("juan@sahod.test", UserRole.Employee, employee.Id), TestApi.Json, Ct);
        var second = await api.Admin.PostAsJsonAsync("/api/users", Request("juan2@sahod.test", UserRole.Employee, employee.Id), TestApi.Json, Ct);
        var staffWithLink = await api.Admin.PostAsJsonAsync("/api/users", Request("boss@sahod.test", UserRole.Approver, employee.Id), TestApi.Json, Ct);

        Assert.Equal(HttpStatusCode.BadRequest, noLink.StatusCode);
        Assert.Equal(HttpStatusCode.Created, linked.StatusCode);
        Assert.Equal(employee.Id, (await linked.ReadAsync<UserResponse>()).EmployeeId);
        Assert.Equal(HttpStatusCode.BadRequest, second.StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, staffWithLink.StatusCode);
    }

    [Fact]
    public async Task Creating_an_account_is_audited_without_the_password()
    {
        await using var api = await TestApi.StartAsync(mySql);

        var audit = await api.Factory.QueryDbAsync(db => db.AuditEntries.Where(a => a.Action == "UserCreated").ToListAsync(Ct));

        Assert.Equal(2, audit.Count); // the officer and the approver made by the test setup
        Assert.All(audit, a => Assert.DoesNotContain(TestApi.Password, a.DetailsJson!, StringComparison.Ordinal));
    }
}
