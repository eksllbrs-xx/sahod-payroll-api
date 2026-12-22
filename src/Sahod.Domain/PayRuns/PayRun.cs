using Sahod.Domain.Calendar;

namespace Sahod.Domain.PayRuns;

public enum PayRunStatus
{
    /// <summary>Payslips can be read, recomputed or discarded.</summary>
    Draft,

    /// <summary>Final: nothing about the run changes again (ADR-004).</summary>
    Approved,
}

/// <summary>An employee left out of a run, and why. The payroll officer pays them outside the run.</summary>
public sealed record Exclusion(Guid EmployeeId, string EmployeeNo, string Reason);

/// <summary>The payroll for one semi-monthly period. Its payslips are stored separately (see <see cref="Payslip"/>).</summary>
public sealed class PayRun
{
    private PayRun()
    {
    }

    public PayRun(PayPeriod period, Guid preparedBy, DateTime nowUtc)
    {
        Id = Guid.CreateVersion7(nowUtc);
        PeriodStart = period.Start;
        PeriodEnd = period.End;
        Status = PayRunStatus.Draft;
        CreatedUtc = nowUtc;
        MarkComputed(preparedBy, nowUtc, [], inputsHash: string.Empty);
    }

    public Guid Id { get; private set; }

    public DateOnly PeriodStart { get; private set; }

    public DateOnly PeriodEnd { get; private set; }

    public PayRunStatus Status { get; private set; }

    /// <summary>Who last computed the payslips: they may not approve them.</summary>
    public Guid PreparedBy { get; private set; }

    public DateTime PreparedUtc { get; private set; }

    public Guid? ApprovedBy { get; private set; }

    public DateTime? ApprovedUtc { get; private set; }

    public DateTime CreatedUtc { get; private set; }

    public IReadOnlyList<Exclusion> Exclusions { get; private set; } = [];

    /// <summary>
    /// A fingerprint of everything the payslips were computed from (salaries, timesheets, holidays, rate versions).
    /// Approval checks it is unchanged, so a run can't be approved with payslips that no longer match their inputs.
    /// </summary>
    public string InputsHash { get; private set; } = string.Empty;

    /// <summary>Concurrency token, increased by every change (ADR-005).</summary>
    public int Version { get; private set; }

    public PayPeriod Period => PayPeriod.StartingOn(PeriodStart);

    /// <summary>Records that the payslips were (re)computed by <paramref name="actor"/>.</summary>
    public void MarkComputed(Guid actor, DateTime nowUtc, IReadOnlyList<Exclusion> exclusions, string inputsHash)
    {
        EnsureDraft("recomputed");
        PreparedBy = actor;
        PreparedUtc = nowUtc;
        Exclusions = exclusions;
        InputsHash = inputsHash;
        Version++;
    }

    public void Approve(Guid approver, DateTime nowUtc, string currentInputsHash)
    {
        EnsureDraft("approved again");
        if (currentInputsHash != InputsHash)
        {
            throw new PayRunStateException(
                $"Timesheets, salaries, holidays or rates for {Period} changed after the payslips were computed. Recompute the run, check it, then approve.");
        }

        if (approver == PreparedBy)
        {
            throw new SeparationOfDutiesException("A pay run must be approved by someone other than the person who prepared it.");
        }

        Status = PayRunStatus.Approved;
        ApprovedBy = approver;
        ApprovedUtc = nowUtc;
        Version++;
    }

    /// <summary>Throws unless the run is still a draft; call before discarding it.</summary>
    public void EnsureDraft(string action)
    {
        if (Status != PayRunStatus.Draft)
        {
            throw new PayRunStateException($"The pay run for {Period} is approved and can't be {action}.");
        }
    }
}

/// <summary>The action doesn't fit the run's current state, e.g. recomputing an approved run. The API answers 409.</summary>
public sealed class PayRunStateException(string message) : Exception(message);

/// <summary>The same person would prepare and approve a run. The API answers 403.</summary>
public sealed class SeparationOfDutiesException(string message) : Exception(message);
