using Sahod.Domain.Calendar;
using Sahod.Domain.PayRuns;

namespace Sahod.UnitTests.PayRuns;

public sealed class PayRunTests
{
    private static readonly DateTime Now = new(2026, 6, 16, 1, 0, 0, DateTimeKind.Utc);
    private static readonly Guid Officer = Guid.NewGuid();
    private static readonly Guid Approver = Guid.NewGuid();

    private static PayRun Prepared(string hash = "H1")
    {
        var run = new PayRun(PayPeriod.StartingOn(new DateOnly(2026, 6, 1)), Officer, Now);
        run.MarkComputed(Officer, Now, [], hash);
        return run;
    }

    [Fact]
    public void A_new_run_is_a_draft_prepared_by_its_creator()
    {
        var run = Prepared();

        Assert.Equal(PayRunStatus.Draft, run.Status);
        Assert.Equal(Officer, run.PreparedBy);
        Assert.Equal(new DateOnly(2026, 6, 15), run.PeriodEnd);
        Assert.Null(run.ApprovedBy);
    }

    [Fact]
    public void A_second_person_can_approve_when_the_inputs_are_unchanged()
    {
        var run = Prepared();
        var version = run.Version;

        run.Approve(Approver, Now.AddHours(1), "H1");

        Assert.Equal(PayRunStatus.Approved, run.Status);
        Assert.Equal(Approver, run.ApprovedBy);
        Assert.True(run.Version > version);
    }

    [Fact]
    public void The_preparer_cannot_approve_their_own_run()
    {
        var run = Prepared();

        Assert.Throws<SeparationOfDutiesException>(() => run.Approve(Officer, Now, "H1"));
        Assert.Equal(PayRunStatus.Draft, run.Status);
    }

    [Fact]
    public void Whoever_recomputes_becomes_the_preparer()
    {
        // An approver must not get round the rule by having someone else prepare, then recomputing themselves.
        var run = Prepared();
        run.MarkComputed(Approver, Now, [], "H1");

        Assert.Throws<SeparationOfDutiesException>(() => run.Approve(Approver, Now, "H1"));
    }

    [Fact]
    public void Approval_is_refused_when_inputs_changed_after_computing()
    {
        var run = Prepared("H1");

        var error = Assert.Throws<PayRunStateException>(() => run.Approve(Approver, Now, "H2"));
        Assert.Contains("Recompute", error.Message);
        Assert.Equal(PayRunStatus.Draft, run.Status);
    }

    [Fact]
    public void An_approved_run_cannot_be_recomputed_approved_again_or_discarded()
    {
        var run = Prepared();
        run.Approve(Approver, Now, "H1");

        Assert.Throws<PayRunStateException>(() => run.MarkComputed(Officer, Now, [], "H1"));
        Assert.Throws<PayRunStateException>(() => run.Approve(Guid.NewGuid(), Now, "H1"));
        Assert.Throws<PayRunStateException>(() => run.EnsureDraft("discarded"));
    }

    [Fact]
    public void Only_the_1st_or_the_16th_starts_a_period() =>
        Assert.Throws<Sahod.Domain.PayrollRuleException>(() => PayPeriod.StartingOn(new DateOnly(2026, 6, 2)));
}
