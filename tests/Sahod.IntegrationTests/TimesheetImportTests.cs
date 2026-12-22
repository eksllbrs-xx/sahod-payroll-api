using System.Net;
using System.Text;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Sahod.Api.Features.Timesheets;
using Sahod.IntegrationTests.Infrastructure;

namespace Sahod.IntegrationTests;

public sealed class TimesheetImportTests(MySqlFixture mySql)
{
    private const string Header = "employee_no,date,regular_hours,overtime_hours,night_hours,absent";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static Task<HttpResponseMessage> Import(HttpClient client, string csv, string contentType = "text/csv") =>
        client.PostAsync("/api/timesheets/import", new StringContent(csv, Encoding.UTF8, contentType), Ct);

    private static async Task<TestApi> StartAsync(MySqlFixture mySql)
    {
        var api = await TestApi.StartAsync(mySql);
        await api.CreateEmployeeAsync("E-0001");
        await api.CreateEmployeeAsync("E-0002");
        return api;
    }

    [Fact]
    public async Task Imports_new_entries_and_replaces_existing_ones()
    {
        await using var api = await StartAsync(mySql);
        await Import(api.Officer, $"{Header}\nE-0001,2026-06-01,8,3,0,\n");

        var response = await Import(api.Officer, $"""
            {Header}
            e-0001,2026-06-01,8,1,0,
            E-0001,2026-06-02,0,0,0,yes

            E-0002,2026-06-01,7.5,,,no
            """);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(new ImportResult(3, 2, 1), await response.ReadAsync<ImportResult>());
        var entries = await api.Factory.QueryDbAsync(db => db.TimesheetEntries.OrderBy(t => t.WorkDate).ThenByDescending(t => t.RegularHours).ToListAsync(Ct));
        Assert.Equal([1m, 0m, 0m], entries.Select(e => e.OvertimeHours));
        Assert.True(entries.Single(e => e.WorkDate == new DateOnly(2026, 6, 2)).Absent);
    }

    [Fact]
    public async Task One_bad_row_imports_nothing_and_every_error_is_listed_by_line()
    {
        await using var api = await StartAsync(mySql);

        var response = await Import(api.Officer, $"""
            {Header}
            E-0001,2026-06-01,8,0,0,
            E-0009,2026-06-01,8,0,0,
            E-0001,2026-06-06,0,0,0,yes
            E-0002,2026-13-01,eight,0,0,maybe
            E-0001,2026-06-01,4,0,0,
            E-0002,2026-06-02,8,0
            """);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        var errors = (await response.ReadJsonAsync()).GetProperty("rowErrors").EnumerateArray()
            .Select(e => (e.GetProperty("line").GetInt32(), e.GetProperty("message").GetString()!)).ToList();
        Assert.Equal([3, 4, 5, 6, 7], errors.Select(e => e.Item1));
        Assert.Contains("no employee E-0009", errors[0].Item2, StringComparison.Ordinal);
        Assert.Contains("an absence is a working day", errors[1].Item2, StringComparison.Ordinal);
        Assert.Contains("is not a date", errors[2].Item2, StringComparison.Ordinal);
        Assert.Contains("is not a number", errors[2].Item2, StringComparison.Ordinal);
        Assert.Contains("should be yes, no or empty", errors[2].Item2, StringComparison.Ordinal);
        Assert.Contains("already on line 2", errors[3].Item2, StringComparison.Ordinal);
        Assert.Contains("Expected 6 values", errors[4].Item2, StringComparison.Ordinal);
        Assert.Equal(0, await api.Factory.QueryDbAsync(db => db.TimesheetEntries.CountAsync(Ct)));
    }

    [Theory]
    [InlineData("employee,date,hours\nE-0001,2026-06-01,8", "first line must be the header")]
    [InlineData(Header + "\n", "no rows")]
    public async Task Refuses_a_file_without_the_header_or_rows(string csv, string message)
    {
        await using var api = await StartAsync(mySql);

        var response = await Import(api.Officer, csv);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Contains(message, (await response.ReadJsonAsync()).GetProperty("rowErrors")[0].GetProperty("message").GetString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Needs_a_csv_body_of_at_most_1_mb()
    {
        await using var api = await StartAsync(mySql);

        var json = await Import(api.Officer, JsonSerializer.Serialize(new { rows = 1 }), "application/json");
        var huge = await Import(api.Officer, Header + "\n" + new string('x', 1024 * 1024));

        Assert.Equal(HttpStatusCode.UnsupportedMediaType, json.StatusCode);
        Assert.Equal(HttpStatusCode.RequestEntityTooLarge, huge.StatusCode);
    }

    [Fact]
    public async Task Approvers_cannot_import()
    {
        await using var api = await StartAsync(mySql);

        Assert.Equal(HttpStatusCode.Forbidden, (await Import(api.Approver, $"{Header}\nE-0001,2026-06-01,8,0,0,")).StatusCode);
    }
}
