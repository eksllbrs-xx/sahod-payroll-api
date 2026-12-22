using System.Net;
using System.Net.Http.Json;
using Sahod.Api.Features.Auth;
using Sahod.Domain.Users;
using Sahod.IntegrationTests.Infrastructure;

namespace Sahod.IntegrationTests;

public sealed class AuthTests(MySqlFixture mySql)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static Task<HttpResponseMessage> Login(HttpClient client, string email, string password) =>
        client.PostAsJsonAsync("/api/auth/login", new LoginRequest(email, password), Ct);

    [Fact]
    public async Task Sign_in_returns_a_token_with_the_users_role()
    {
        await using var api = await TestApi.StartAsync(mySql);

        var response = await Login(api.Anonymous, "OFFICER@sahod.test ", TestApi.Password);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var login = await response.ReadAsync<LoginResponse>();
        Assert.Equal(UserRole.PayrollOfficer, login.User.Role);
        Assert.Equal(UserRole.PayrollOfficer, (await (await api.Officer.GetAsync("/api/auth/me", Ct)).ReadAsync<UserResponse>()).Role);
    }

    [Fact]
    public async Task Wrong_password_and_unknown_email_get_the_same_answer()
    {
        await using var api = await TestApi.StartAsync(mySql);

        var wrongPassword = await Login(api.Anonymous, "officer@sahod.test", "not-the-password");
        var unknownEmail = await Login(api.Anonymous, "nobody@sahod.test", "not-the-password");

        Assert.Equal(HttpStatusCode.Unauthorized, wrongPassword.StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, unknownEmail.StatusCode);
        Assert.Equal((await wrongPassword.ReadJsonAsync()).GetProperty("detail").GetString(),
            (await unknownEmail.ReadJsonAsync()).GetProperty("detail").GetString());
    }

    [Fact]
    public async Task Five_failures_lock_the_account_for_15_minutes()
    {
        await using var api = await TestApi.StartAsync(mySql);
        for (var i = 0; i < 5; i++)
        {
            await Login(api.Anonymous, "officer@sahod.test", "not-the-password");
        }

        Assert.Equal(HttpStatusCode.Unauthorized, (await Login(api.Anonymous, "officer@sahod.test", TestApi.Password)).StatusCode);

        api.Factory.Time.Advance(TimeSpan.FromMinutes(15));
        Assert.Equal(HttpStatusCode.OK, (await Login(api.Anonymous, "officer@sahod.test", TestApi.Password)).StatusCode);
    }

    [Fact]
    public async Task Sign_in_is_rate_limited_per_client()
    {
        // In-memory test clients share one (unknown) address. Setting up the test signs in 3 times, leaving 2 of 5.
        await using var api = await TestApi.StartAsync(mySql, new Dictionary<string, string?> { ["Auth:RateLimitPermitLimit"] = "5" });

        var statuses = new List<HttpStatusCode>();
        for (var i = 0; i < 4; i++)
        {
            statuses.Add((await Login(api.Anonymous, "nobody@sahod.test", "x")).StatusCode);
        }

        Assert.Equal([HttpStatusCode.Unauthorized, HttpStatusCode.Unauthorized, HttpStatusCode.TooManyRequests, HttpStatusCode.TooManyRequests], statuses);
    }

    [Theory]
    [InlineData("/api/auth/me")]
    [InlineData("/api/employees")]
    [InlineData("/api/users")]
    public async Task Endpoints_need_a_token(string path)
    {
        await using var api = await TestApi.StartAsync(mySql);

        Assert.Equal(HttpStatusCode.Unauthorized, (await api.Anonymous.GetAsync(path, Ct)).StatusCode);
    }

    [Fact]
    public async Task A_token_signed_with_another_key_is_refused()
    {
        await using var api = await TestApi.StartAsync(mySql);
        var forged = api.Factory.CreateClient();
        forged.DefaultRequestHeaders.Authorization = new("Bearer",
            "eyJhbGciOiJIUzI1NiIsInR5cCI6IkpXVCJ9.eyJzdWIiOiIwMDAwMDAwMC0wMDAwLTAwMDAtMDAwMC0wMDAwMDAwMDAwMDAiLCJyb2xlIjoiQWRtaW4ifQ.c2lnbmF0dXJlLW1hZGUtdXA");

        Assert.Equal(HttpStatusCode.Unauthorized, (await forged.GetAsync("/api/users", Ct)).StatusCode);
    }
}
