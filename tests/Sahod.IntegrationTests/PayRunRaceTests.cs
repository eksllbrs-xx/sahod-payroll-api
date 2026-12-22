using System.Net;
using System.Net.Http.Json;
using Microsoft.EntityFrameworkCore;
using Sahod.Api.Features.PayRuns;
using Sahod.Api.Features.Timesheets;
using Sahod.Domain.PayRuns;
using Sahod.IntegrationTests.Infrastructure;

namespace Sahod.IntegrationTests;

/// <summary>Simultaneous requests on one pay run (ADR-005, ADR-009). None may end in a 500 or a half-finished run.</summary>
public sealed class PayRunRaceTests(MySqlFixture mySql)
{
    private const int Rounds = 12;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    // Hired before the first period used, so everyone is paid in every round.
    private static readonly DateOnly HiredOn = new(2025, 12, 1);

    private static DateOnly Period(int i) => new(2026, 1 + (i / 2), i % 2 == 0 ? 1 : 16);

    [Fact]
    public async Task Simultaneous_approvals_succeed_exactly_once()
    {
        await using var api = await TestApi.StartAsync(mySql);
        await api.CreateEmployeeAsync();
        var run = await api.PrepareAsync(new DateOnly(2026, 6, 1));

        var responses = await Task.WhenAll(Enumerable.Range(0, 10).Select(_ => api.Approver.PostAsync($"/api/pay-runs/{run.Id}/approve", null, Ct)));

        Assert.Equal(1, responses.Count(r => r.StatusCode == HttpStatusCode.OK));
        Assert.All(responses.Where(r => r.StatusCode != HttpStatusCode.OK), r => Assert.Equal(HttpStatusCode.Conflict, r.StatusCode));
    }

    [Fact]
    public async Task Simultaneous_prepares_of_one_period_create_one_run()
    {
        await using var api = await TestApi.StartAsync(mySql);
        await api.CreateEmployeeAsync();

        var responses = await Task.WhenAll(Enumerable.Range(0, 6).Select(_ =>
            api.Officer.PostAsJsonAsync("/api/pay-runs", new PreparePayRunRequest(new DateOnly(2026, 6, 1)), TestApi.Json, Ct)));

        Assert.Equal(1, responses.Count(r => r.StatusCode == HttpStatusCode.Created));
        Assert.All(responses.Where(r => r.StatusCode != HttpStatusCode.Created), r => Assert.Equal(HttpStatusCode.Conflict, r.StatusCode));
        Assert.Equal(1, await api.Factory.QueryDbAsync(db => db.Payslips.CountAsync(Ct)));
    }

    [Fact]
    public async Task An_approval_racing_a_recompute_never_freezes_a_half_replaced_run()
    {
        await using var api = await TestApi.StartAsync(mySql);
        await api.CreateEmployeeAsync("E-0001", HiredOn);
        await api.CreateEmployeeAsync("E-0002", HiredOn);
        await api.CreateEmployeeAsync("E-0003", HiredOn);

        for (var i = 0; i < Rounds; i++)
        {
            var run = await api.PrepareAsync(Period(i));
            var recompute = api.Officer.PostAsync($"/api/pay-runs/{run.Id}/recompute", null, Ct);
            var approve = api.Approver.PostAsync($"/api/pay-runs/{run.Id}/approve", null, Ct);
            var (r, a) = (await recompute, await approve);

            Assert.Equal(HttpStatusCode.OK, a.StatusCode); // inputs are unchanged either way
            Assert.Contains(r.StatusCode, new[] { HttpStatusCode.OK, HttpStatusCode.Conflict }); // conflict if the approval went first
            var stored = await api.Factory.QueryDbAsync(db => db.Payslips.Where(p => p.PayRunId == run.Id).Include(p => p.Lines).ToListAsync(Ct));
            Assert.Equal(3, stored.Count);
            Assert.All(stored, p => Assert.Equal(p.Gross, p.Lines.Where(l => l.Kind == Sahod.Domain.Pay.LineKind.Earning).Sum(l => l.Amount)));
        }
    }

    [Fact]
    public async Task A_timesheet_change_racing_an_approval_either_lands_before_it_or_is_refused()
    {
        await using var api = await TestApi.StartAsync(mySql);
        var employee = await api.CreateEmployeeAsync(hiredOn: HiredOn);
        var outcomes = new List<string>();

        for (var i = 0; i < Rounds; i++)
        {
            var period = Period(i);
            var run = await api.PrepareAsync(period);
            var day = period.AddDays(1);
            var edit = api.Officer.PutAsJsonAsync($"/api/timesheets/{employee.Id}/{day:yyyy-MM-dd}", new TimesheetRequest(8, 2), TestApi.Json, Ct);
            // Stagger the approval by 0-45 ms so that, across the rounds, each side gets in first some of the time.
            var approve = Task.Delay(i % 4 * 15, Ct).ContinueWith(_ => api.Approver.PostAsync($"/api/pay-runs/{run.Id}/approve", null, Ct), Ct).Unwrap();
            var (e, a) = (await edit, await approve);

            // Never both: an approved run whose timesheets changed afterwards would be wrong (or 500 on a deadlock).
            Assert.False(e.StatusCode == HttpStatusCode.OK && a.StatusCode == HttpStatusCode.OK, $"round {i}: both succeeded");
            Assert.Contains(e.StatusCode, new[] { HttpStatusCode.OK, HttpStatusCode.Conflict });
            Assert.Contains(a.StatusCode, new[] { HttpStatusCode.OK, HttpStatusCode.Conflict });
            outcomes.Add(a.StatusCode == HttpStatusCode.OK ? "approved first" : "edit first");

            var status = await api.Factory.QueryDbAsync(db => db.PayRuns.Where(r => r.Id == run.Id).Select(r => r.Status).SingleAsync(Ct));
            Assert.Equal(a.StatusCode == HttpStatusCode.OK ? PayRunStatus.Approved : PayRunStatus.Draft, status);
        }

        Assert.Contains("approved first", outcomes); // otherwise one of the two paths went untested
        Assert.Contains("edit first", outcomes);
        TestContext.Current.TestOutputHelper!.WriteLine("Timesheet vs approval: " + string.Join(", ", outcomes.GroupBy(o => o).Select(g => $"{g.Key} ×{g.Count()}")));
    }
}
