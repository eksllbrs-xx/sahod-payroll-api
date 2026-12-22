using System.Net;
using System.Net.Http.Json;
using Microsoft.EntityFrameworkCore;
using Sahod.Api.Features.Holidays;
using Sahod.Api.Features.Timesheets;
using Sahod.Domain.Calendar;
using Sahod.IntegrationTests.Infrastructure;

namespace Sahod.IntegrationTests;

/// <summary>June 2026: the 1st is a Monday, the 6th a Saturday, the 12th (Independence Day) a Friday.</summary>
public sealed class TimesheetTests(MySqlFixture mySql)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static async Task<(TestApi Api, Guid EmployeeId)> StartAsync(MySqlFixture mySql)
    {
        var api = await TestApi.StartAsync(mySql);
        await api.Officer.PutAsJsonAsync("/api/holidays/2026",
            new[] { new HolidayDto(new DateOnly(2026, 6, 12), HolidayKind.Regular, "Independence Day") }, TestApi.Json, Ct);
        return (api, (await api.CreateEmployeeAsync()).Id);
    }

    [Fact]
    public async Task Records_hours_and_reports_the_day_type()
    {
        var (api, id) = await StartAsync(mySql);
        await using var _ = api;

        var rest = await api.Officer.PutAsJsonAsync($"/api/timesheets/{id}/2026-06-06", new TimesheetRequest(8, 1), TestApi.Json, Ct);
        var holiday = await api.Officer.PutAsJsonAsync($"/api/timesheets/{id}/2026-06-12", new TimesheetRequest(8, NightHours: 2), TestApi.Json, Ct);

        Assert.Equal(DayType.RestDay, (await rest.ReadAsync<TimesheetResponse>()).DayType);
        Assert.Equal(DayType.RegularHoliday, (await holiday.ReadAsync<TimesheetResponse>()).DayType);
    }

    [Fact]
    public async Task Saving_the_same_date_again_replaces_the_entry()
    {
        var (api, id) = await StartAsync(mySql);
        await using var _ = api;

        await api.Officer.PutAsJsonAsync($"/api/timesheets/{id}/2026-06-02", new TimesheetRequest(8, 3), TestApi.Json, Ct);
        await api.Officer.PutAsJsonAsync($"/api/timesheets/{id}/2026-06-02", new TimesheetRequest(8, 1), TestApi.Json, Ct);
        var entries = await (await api.Approver.GetAsync("/api/timesheets?from=2026-06-01&to=2026-06-15", Ct)).ReadAsync<List<TimesheetResponse>>();

        Assert.Equal(1m, Assert.Single(entries).OvertimeHours);
    }

    [Theory]
    [InlineData("2026-06-02", 9, 0, 0, false, "beyond 8 as overtime")]
    [InlineData("2026-06-02", 4, 0, 5, false, "night hours")]
    [InlineData("2026-06-06", 0, 0, 0, true, "an absence is a working day")]   // a Saturday
    [InlineData("2026-06-12", 0, 0, 0, true, "an absence is a working day")]   // a regular holiday
    [InlineData("2025-12-31", 8, 0, 0, false, "not employed")]                 // before the hire date
    public async Task Refuses_entries_that_break_a_rule(string date, decimal regular, decimal overtime, decimal night, bool absent, string message)
    {
        var (api, id) = await StartAsync(mySql);
        await using var _ = api;

        var response = await api.Officer.PutAsJsonAsync($"/api/timesheets/{id}/{date}", new TimesheetRequest(regular, overtime, night, absent), TestApi.Json, Ct);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Contains(message, (await response.ReadJsonAsync()).GetProperty("detail").GetString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task The_database_refuses_impossible_hours_even_without_the_api()
    {
        var (api, id) = await StartAsync(mySql);
        await using var _ = api;

        var error = await Assert.ThrowsAnyAsync<Exception>(() => api.Factory.QueryDbAsync(db => db.Database.ExecuteSqlInterpolatedAsync(
            $"INSERT INTO timesheet_entries (EmployeeId, WorkDate, RegularHours, OvertimeHours, NightHours, Absent) VALUES ({id}, '2026-06-02', 9, 0, 0, FALSE)", Ct)));

        Assert.Contains("CK_timesheet_regular", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Unknown_employees_get_404_and_deleting_is_idempotent()
    {
        var (api, id) = await StartAsync(mySql);
        await using var _ = api;
        await api.Officer.PutAsJsonAsync($"/api/timesheets/{id}/2026-06-02", new TimesheetRequest(8, 1), TestApi.Json, Ct);

        var unknown = await api.Officer.PutAsJsonAsync($"/api/timesheets/{Guid.NewGuid()}/2026-06-02", new TimesheetRequest(8), TestApi.Json, Ct);
        var first = await api.Officer.DeleteAsync($"/api/timesheets/{id}/2026-06-02", Ct);
        var second = await api.Officer.DeleteAsync($"/api/timesheets/{id}/2026-06-02", Ct);

        Assert.Equal(HttpStatusCode.NotFound, unknown.StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, first.StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, second.StatusCode);
        Assert.Equal(0, await api.Factory.QueryDbAsync(db => db.TimesheetEntries.CountAsync(Ct)));
    }

    [Fact]
    public async Task Listing_is_limited_to_62_days()
    {
        var (api, _) = await StartAsync(mySql);
        await using var __ = api;

        Assert.Equal(HttpStatusCode.BadRequest, (await api.Officer.GetAsync("/api/timesheets?from=2026-06-01&to=2026-08-15", Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await api.Officer.GetAsync("/api/timesheets?from=2026-06-15&to=2026-06-01", Ct)).StatusCode);
    }
}
