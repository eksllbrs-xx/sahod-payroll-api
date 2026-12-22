using System.Net;
using System.Net.Http.Json;
using Sahod.Api.Features.Holidays;
using Sahod.Domain.Calendar;
using Sahod.IntegrationTests.Infrastructure;

namespace Sahod.IntegrationTests;

public sealed class HolidayTests(MySqlFixture mySql)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static readonly HolidayDto[] Some2026 =
    [
        new(new DateOnly(2026, 6, 12), HolidayKind.Regular, "Independence Day"),
        new(new DateOnly(2026, 1, 1), HolidayKind.Regular, "New Year's Day"),
        new(new DateOnly(2026, 8, 21), HolidayKind.SpecialNonWorking, "Ninoy Aquino Day"),
    ];

    [Fact]
    public async Task A_years_calendar_is_replaced_as_a_whole()
    {
        await using var api = await TestApi.StartAsync(mySql);
        await api.Officer.PutAsJsonAsync("/api/holidays/2026", Some2026, TestApi.Json, Ct);
        await api.Officer.PutAsJsonAsync("/api/holidays/2027", new[] { new HolidayDto(new DateOnly(2027, 1, 1), HolidayKind.Regular, "New Year's Day") }, TestApi.Json, Ct);

        var replaced = await api.Officer.PutAsJsonAsync("/api/holidays/2026", Some2026[..2], TestApi.Json, Ct);
        var year2026 = await (await api.Approver.GetAsync("/api/holidays/2026", Ct)).ReadAsync<List<HolidayDto>>();
        var year2027 = await (await api.Approver.GetAsync("/api/holidays/2027", Ct)).ReadAsync<List<HolidayDto>>();

        Assert.Equal(HttpStatusCode.OK, replaced.StatusCode);
        Assert.Equal([new DateOnly(2026, 1, 1), new DateOnly(2026, 6, 12)], year2026.Select(h => h.Date));
        Assert.Single(year2027); // other years are untouched
    }

    [Fact]
    public async Task Refuses_dates_outside_the_year_and_duplicates()
    {
        await using var api = await TestApi.StartAsync(mySql);
        HolidayDto[] holidays =
        [
            new(new DateOnly(2027, 1, 1), HolidayKind.Regular, "Next year"),
            new(new DateOnly(2026, 6, 12), HolidayKind.Regular, "Independence Day"),
            new(new DateOnly(2026, 6, 12), HolidayKind.SpecialNonWorking, "Again"),
        ];

        var response = await api.Officer.PutAsJsonAsync("/api/holidays/2026", holidays, TestApi.Json, Ct);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        var errors = (await response.ReadJsonAsync()).GetProperty("errors").GetProperty("holidays");
        Assert.Equal(2, errors.GetArrayLength());
    }

    [Fact]
    public async Task Only_payroll_officers_change_the_calendar()
    {
        await using var api = await TestApi.StartAsync(mySql);

        Assert.Equal(HttpStatusCode.Forbidden, (await api.Approver.PutAsJsonAsync("/api/holidays/2026", Some2026, TestApi.Json, Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await api.Officer.GetAsync("/api/holidays/1999", Ct)).StatusCode);
    }
}
