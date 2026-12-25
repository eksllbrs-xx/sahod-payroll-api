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
/// <param name="HiredOn">The employee's first day; null if it is before the period. Days before it are not paid.</param>
/// <param name="EndedOn">The employee's last day; null if they are still employed. Days after it are not paid.</param>
/// <param name="EarlierInMonth">
/// For a second-half run: the contributions the employee's approved first-half payslip of the same month
/// deducted. The second run takes the rest of the monthly amount (ADR-011). Null if there is none.
/// </param>
/// <param name="EarlierInYear">
/// Set only in the employee's last run of the year with this employer (the second December run, or the run in
/// which they leave): what their approved payslips earlier in the year added up to. The run then withholds the
/// year's tax less what was withheld already, or refunds the excess (ADR-012).
/// </param>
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
    decimal? BasicEarnedEarlierInYear = null,
    DateOnly? HiredOn = null,
    DateOnly? EndedOn = null,
    MonthContributions? EarlierInMonth = null,
    YearToDate? EarlierInYear = null);

/// <summary>Totals of an employee's approved payslips earlier in the year: taxable pay and the tax withheld from it.</summary>
public sealed record YearToDate(decimal TaxablePay, decimal TaxWithheld);

/// <summary>The contributions one payslip deducted (employee shares) and listed (employer shares).</summary>
public sealed record MonthContributions(
    decimal SssEmployee,
    decimal SssEmployer,
    decimal SssEc,
    decimal PhilHealthEmployee,
    decimal PhilHealthEmployer,
    decimal PagIbigEmployee,
    decimal PagIbigEmployer);
