using Sahod.Domain.Calendar;

namespace Sahod.Domain.Employees;

/// <summary>An employee on the payroll, with their append-only salary history.</summary>
public sealed class Employee
{
    public const int EmployeeNoMaxLength = 20;
    public const int NameMaxLength = 100;

    private readonly List<Salary> _salaries = [];

    private Employee()
    {
    }

    public Employee(string employeeNo, string fullName, string? email, DateOnly hiredOn, IReadOnlySet<DayOfWeek> restDays, DateTime createdUtc)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(employeeNo);
        Id = Guid.CreateVersion7(createdUtc);
        EmployeeNo = employeeNo.Trim().ToUpperInvariant();
        HiredOn = hiredOn;
        CreatedUtc = createdUtc;
        Update(fullName, email, restDays, endedOn: null);
    }

    public Guid Id { get; private set; }

    /// <summary>The company's own number for the employee, e.g. "E-0042". Unique, stored upper-case.</summary>
    public string EmployeeNo { get; private set; } = string.Empty;

    public string FullName { get; private set; } = string.Empty;

    public string? Email { get; private set; }

    public DateOnly HiredOn { get; private set; }

    /// <summary>The last day of employment, if they have left.</summary>
    public DateOnly? EndedOn { get; private set; }

    /// <summary>Weekly rest days. Stored as a bit set: bit n is <see cref="DayOfWeek"/> n.</summary>
    public int RestDayMask { get; private set; }

    /// <summary>The user account the employee signs in with to read their payslips, if any.</summary>
    public Guid? UserId { get; private set; }

    public DateTime CreatedUtc { get; private set; }

    public IReadOnlyList<Salary> Salaries => _salaries;

    public IReadOnlySet<DayOfWeek> RestDays =>
        Enum.GetValues<DayOfWeek>().Where(d => (RestDayMask & (1 << (int)d)) != 0).ToHashSet();

    public void Update(string fullName, string? email, IReadOnlySet<DayOfWeek> restDays, DateOnly? endedOn)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(fullName);
        if (restDays.Count is 0 or > 2 || restDays.Any(d => !Enum.IsDefined(d)))
        {
            throw new PayrollRuleException("An employee has one or two rest days a week.");
        }

        if (endedOn < HiredOn)
        {
            throw new PayrollRuleException("The end date can't be before the hire date.");
        }

        FullName = fullName.Trim();
        Email = string.IsNullOrWhiteSpace(email) ? null : email.Trim().ToLowerInvariant();
        RestDayMask = restDays.Aggregate(0, (mask, d) => mask | (1 << (int)d));
        EndedOn = endedOn;
    }

    public bool IsEmployedOn(DateOnly date) => date >= HiredOn && (EndedOn is null || date <= EndedOn);

    public void LinkUser(Guid userId)
    {
        if (UserId is not null)
        {
            throw new PayrollRuleException($"Employee {EmployeeNo} already has a user account.");
        }

        UserId = userId;
    }

    /// <summary>
    /// Adds a salary from a pay period's first day (the 1st or the 16th). The salary in effect on a period's
    /// first day applies to the whole period, so a salary can't start in the middle of one.
    /// </summary>
    public Salary AddSalary(DateOnly effectiveFrom, decimal monthlyBasic, Guid createdBy, DateTime createdUtc)
    {
        if (effectiveFrom.Day is not (1 or 16))
        {
            throw new PayrollRuleException("A salary starts on the first day of a pay period: the 1st or the 16th.");
        }

        if (monthlyBasic is <= 0 or > Salary.MaximumMonthly || monthlyBasic != Money.Round(monthlyBasic))
        {
            throw new PayrollRuleException("The monthly salary must be a peso amount above zero, with at most two decimals.");
        }

        if (PayPeriod.Containing(HiredOn).Start > effectiveFrom)
        {
            throw new PayrollRuleException("A salary can't start before the pay period the employee was hired in.");
        }

        if (_salaries.Any(s => s.EffectiveFrom == effectiveFrom))
        {
            throw new PayrollRuleException($"There is already a salary from {effectiveFrom:yyyy-MM-dd}. Salary history can't be edited; add a new salary instead.");
        }

        var salary = new Salary(Id, effectiveFrom, monthlyBasic, createdBy, createdUtc);
        _salaries.Add(salary);
        return salary;
    }

    /// <summary>The salary in effect on <paramref name="date"/>: the latest one starting on or before it.</summary>
    public Salary? SalaryOn(DateOnly date) =>
        _salaries.Where(s => s.EffectiveFrom <= date).MaxBy(s => s.EffectiveFrom);
}
