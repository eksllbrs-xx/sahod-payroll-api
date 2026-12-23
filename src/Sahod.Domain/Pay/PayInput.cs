using Sahod.Domain.Calendar;
using Sahod.Domain.Rates;

namespace Sahod.Domain.Pay;

/// <summary>One timesheet entry. Days without an entry count as a normal day: paid by the salary, no premium.</summary>
/// <param name="RegularHours">Hours worked within the first eight (0–8).</param>
/// <param name="OvertimeHours">Hours worked beyond eight.</param>
/// <param name="NightHours">Of the hours worked, how many fell between 10 pm and 6 am.</param>
/// <param name="Absent">An unpaid absence on a working day.</param>
public sealed record WorkDay(DateOnly Date, decimal RegularHours, decimal OvertimeHours = 0, decimal NightHours = 0, bool Absent = false);

/// <summary>Everything needed to compute one employee's payslip for one period.</summary>
/// <param name="MonthlyBasic">The monthly basic salary in effect on the period's first day.</param>
/// <param name="ContributionBase">
/// The monthly salary that SSS, PhilHealth and Pag-IBIG are computed on: the salary in effect on the first day
/// of the month, so both runs of a month deduct the same amount (ADR-006).
/// </param>
/// <param name="Calendar">The employee's rest days and the company's holidays.</param>
/// <param name="Days">Timesheet entries for dates in the period; at most one per date.</param>
/// <param name="BasicEarnedEarlierInYear">
/// For the second December run only (FR-7): the basic pay, less absences, on the employee's approved payslips of
/// the same year. The 13th-month pay is a twelfth of that plus this run's basic pay. Must be null in other runs.
/// </param>
public sealed record PayInput(
    PayPeriod Period,
    decimal MonthlyBasic,
    decimal ContributionBase,
    WorkCalendar Calendar,
    IReadOnlyList<WorkDay> Days,
    StatutoryRates Rates,
    decimal? BasicEarnedEarlierInYear = null);
