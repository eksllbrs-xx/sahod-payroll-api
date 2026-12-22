using Sahod.Domain.Pay;

namespace Sahod.Domain.PayRuns;

/// <summary>
/// A stored payslip: the calculator's result plus a snapshot of who it was for, so an old payslip shows the name
/// and salary as they were when it was approved.
/// </summary>
public sealed class Payslip
{
    private readonly List<PayslipLineEntry> _lines = [];

    private Payslip()
    {
    }

    public Payslip(Guid payRunId, Guid employeeId, string employeeNo, string employeeName, decimal monthlyBasic, ComputedPayslip computed, DateTime nowUtc)
    {
        Id = Guid.CreateVersion7(nowUtc);
        PayRunId = payRunId;
        EmployeeId = employeeId;
        EmployeeNo = employeeNo;
        EmployeeName = employeeName;
        MonthlyBasic = monthlyBasic;
        TaxablePay = computed.TaxablePay;
        Gross = computed.Gross;
        Deductions = computed.Deductions;
        Net = computed.Net;
        EmployerContributions = computed.EmployerContributions;
        _lines.AddRange(computed.Lines.Select((line, i) => new PayslipLineEntry(i + 1, line)));
    }

    public Guid Id { get; private set; }

    public Guid PayRunId { get; private set; }

    public Guid EmployeeId { get; private set; }

    public string EmployeeNo { get; private set; } = string.Empty;

    public string EmployeeName { get; private set; } = string.Empty;

    public decimal MonthlyBasic { get; private set; }

    public decimal TaxablePay { get; private set; }

    public decimal Gross { get; private set; }

    public decimal Deductions { get; private set; }

    public decimal Net { get; private set; }

    public decimal EmployerContributions { get; private set; }

    public IReadOnlyList<PayslipLineEntry> Lines => _lines;
}

/// <summary>One stored line of a payslip, in the order the calculator produced it.</summary>
public sealed class PayslipLineEntry
{
    public const int CodeMaxLength = 30;
    public const int DescriptionMaxLength = 120;

    private PayslipLineEntry()
    {
    }

    internal PayslipLineEntry(int sequence, PayslipLine line)
    {
        Sequence = sequence;
        Code = line.Code;
        Description = line.Description;
        Kind = line.Kind;
        Quantity = line.Quantity;
        Rate = line.Rate is { } rate ? Math.Round(rate, 6) : null; // shown for explanation; the amount was computed unrounded
        Amount = line.Amount;
    }

    public long Id { get; private set; }

    public Guid PayslipId { get; private set; }

    public int Sequence { get; private set; }

    public string Code { get; private set; } = string.Empty;

    public string Description { get; private set; } = string.Empty;

    public LineKind Kind { get; private set; }

    public decimal? Quantity { get; private set; }

    public decimal? Rate { get; private set; }

    public decimal Amount { get; private set; }
}
