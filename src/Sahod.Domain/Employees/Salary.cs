namespace Sahod.Domain.Employees;

/// <summary>A monthly basic salary from a date. Never updated: a raise is a new row (FR-2).</summary>
public sealed class Salary
{
    /// <summary>Fits DECIMAL(12,2) with room to spare; anything above is a typo.</summary>
    public const decimal MaximumMonthly = 10_000_000m;

    private Salary()
    {
    }

    internal Salary(Guid employeeId, DateOnly effectiveFrom, decimal monthlyBasic, Guid createdBy, DateTime createdUtc)
    {
        EmployeeId = employeeId;
        EffectiveFrom = effectiveFrom;
        MonthlyBasic = monthlyBasic;
        CreatedBy = createdBy;
        CreatedUtc = createdUtc;
    }

    public long Id { get; private set; }

    public Guid EmployeeId { get; private set; }

    public DateOnly EffectiveFrom { get; private set; }

    public decimal MonthlyBasic { get; private set; }

    public Guid CreatedBy { get; private set; }

    public DateTime CreatedUtc { get; private set; }
}
