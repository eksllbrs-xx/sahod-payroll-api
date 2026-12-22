using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;
using Sahod.Api.Features.Auth;
using Sahod.Api.Features.Employees;
using Sahod.Api.Features.PayRuns;
using Sahod.Api.Features.Users;
using Sahod.Domain.Users;

namespace Sahod.IntegrationTests.Infrastructure;

/// <summary>A test app plus signed-in clients for each role.</summary>
internal sealed class TestApi : IAsyncDisposable
{
    public const string Password = "Correct-Horse-Battery-42";

    public static JsonSerializerOptions Json { get; } = new(JsonSerializerDefaults.Web) { Converters = { new JsonStringEnumConverter() } };

    private TestApi(SahodApiFactory factory) => Factory = factory;

    public SahodApiFactory Factory { get; }

    public HttpClient Anonymous { get; private set; } = null!;

    public HttpClient Admin { get; private set; } = null!;

    public HttpClient Officer { get; private set; } = null!;

    public HttpClient Approver { get; private set; } = null!;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public static async Task<TestApi> StartAsync(MySqlFixture mySql, IReadOnlyDictionary<string, string?>? settings = null)
    {
        var api = new TestApi(new SahodApiFactory(mySql, settings));
        api.Anonymous = api.Factory.CreateClient();
        api.Admin = await api.SignInAsync(SahodApiFactory.AdminEmail, SahodApiFactory.AdminPassword);
        api.Officer = await api.CreateUserAndSignInAsync("officer@sahod.test", UserRole.PayrollOfficer);
        api.Approver = await api.CreateUserAndSignInAsync("approver@sahod.test", UserRole.Approver);
        return api;
    }

    public async Task<HttpClient> SignInAsync(string email, string password)
    {
        var response = await Factory.CreateClient().PostAsJsonAsync("/api/auth/login", new LoginRequest(email, password), Ct);
        response.EnsureSuccessStatusCode();
        var login = (await response.Content.ReadFromJsonAsync<LoginResponse>(Json, Ct))!;
        var client = Factory.CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", login.AccessToken);
        return client;
    }

    public async Task<HttpClient> CreateUserAndSignInAsync(string email, UserRole role, Guid? employeeId = null)
    {
        var response = await Admin.PostAsJsonAsync("/api/users", new CreateUserRequest(email, "Test " + role, role, Password, employeeId), Json, Ct);
        response.EnsureSuccessStatusCode();
        return await SignInAsync(email, Password);
    }

    public async Task<EmployeeResponse> CreateEmployeeAsync(
        string employeeNo = "E-0001", DateOnly? hiredOn = null, decimal monthlyBasic = 26_100m, DayOfWeek[]? restDays = null)
    {
        var request = new CreateEmployeeRequest(employeeNo, "Juan dela Cruz", "juan@example.com", hiredOn ?? new DateOnly(2026, 1, 5), monthlyBasic, restDays);
        var response = await Officer.PostAsJsonAsync("/api/employees", request, Json, Ct);
        response.EnsureSuccessStatusCode();
        return (await response.Content.ReadFromJsonAsync<EmployeeResponse>(Json, Ct))!;
    }

    public async Task<PayRunResponse> PrepareAsync(DateOnly periodStart)
    {
        var response = await Officer.PostAsJsonAsync("/api/pay-runs", new PreparePayRunRequest(periodStart), Json, Ct);
        Assert.Equal(System.Net.HttpStatusCode.Created, response.StatusCode);
        return await response.ReadAsync<PayRunResponse>();
    }

    public async ValueTask DisposeAsync() => await Factory.DisposeAsync();
}

internal static class HttpExtensions
{
    public static async Task<T> ReadAsync<T>(this HttpResponseMessage response) =>
        (await response.Content.ReadFromJsonAsync<T>(TestApi.Json, TestContext.Current.CancellationToken))!;

    public static async Task<JsonElement> ReadJsonAsync(this HttpResponseMessage response) =>
        await response.Content.ReadFromJsonAsync<JsonElement>(TestContext.Current.CancellationToken);
}
