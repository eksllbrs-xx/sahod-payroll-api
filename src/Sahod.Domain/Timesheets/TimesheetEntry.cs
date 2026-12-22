using Sahod.Domain.Pay;

namespace Sahod.Domain.Timesheets;

/// <summary>What an employee worked on one date. One entry per employee per date.</summary>
public sealed class TimesheetEntry
{
    private TimesheetEntry()
    {
    }

    public TimesheetEntry(Guid employeeId, WorkDay day)
    {
        EmployeeId = employeeId;
        WorkDate = day.Date;
        Set(day);
    }

    public long Id { get; private set; }

    public Guid EmployeeId { get; private set; }

    public DateOnly WorkDate { get; private set; }

    public decimal RegularHours { get; private set; }

    public decimal OvertimeHours { get; private set; }

    public decimal NightHours { get; private set; }

    public bool Absent { get; private set; }

    public WorkDay ToWorkDay() => new(WorkDate, RegularHours, OvertimeHours, NightHours, Absent);

    /// <summary>Replaces the hours. The caller has checked them with <see cref="TimesheetRules.Check"/>.</summary>
    public void Set(WorkDay day)
    {
        if (day.Date != WorkDate)
        {
            throw new InvalidOperationException("A timesheet entry's date can't change.");
        }

        RegularHours = day.RegularHours;
        OvertimeHours = day.OvertimeHours;
        NightHours = day.NightHours;
        Absent = day.Absent;
    }
}
