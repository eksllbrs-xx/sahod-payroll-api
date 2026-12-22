using System.Globalization;
using Sahod.Domain.Calendar;

namespace Sahod.Domain.Pay;

/// <summary>
/// Computes one payslip from its inputs. A pure function: no clock, no database, the same inputs always give
/// the same payslip (ADR-001). The rules are in docs/requirements.md §6.
/// </summary>
public static class PayCalculator
{
    /// <summary>Working days in a year for a five-day week: the monthly salary pays for each of them.</summary>
    public const decimal WorkingDaysPerYear = 261m;

    public const decimal HoursPerDay = 8m;

    public static decimal DailyRate(decimal monthlyBasic) => monthlyBasic * 12m / WorkingDaysPerYear;

    public static decimal HourlyRate(decimal monthlyBasic) => DailyRate(monthlyBasic) / HoursPerDay;

    public static ComputedPayslip Compute(PayInput input)
    {
        if (input.MonthlyBasic <= 0 || input.ContributionBase <= 0)
        {
            throw new PayrollRuleException("The monthly salary must be greater than zero.");
        }

        var days = Classify(input);
        var lines = new List<PayslipLine>();

        Earnings(input, days, lines);
        Contributions(input, lines);
        var taxable = Math.Max(0, Total(lines, LineKind.Earning) - Total(lines, LineKind.Deduction));
        var tax = input.Rates.Withholding.TaxOn(taxable);
        if (tax > 0)
        {
            lines.Add(new PayslipLine("TAX", "Withholding tax", LineKind.Deduction, tax, Quantity: taxable));
        }

        var payslip = new ComputedPayslip(lines, taxable);
        if (payslip.Net < 0)
        {
            throw new PayrollRuleException(
                string.Create(CultureInfo.InvariantCulture, $"Deductions ({payslip.Deductions:N2}) are more than gross pay ({payslip.Gross:N2}) for {input.Period}."));
        }

        return payslip;
    }

    private static List<(WorkDay Day, DayType Type)> Classify(PayInput input)
    {
        var result = new List<(WorkDay, DayType)>();
        var seen = new HashSet<DateOnly>();
        foreach (var day in input.Days)
        {
            if (!input.Period.Contains(day.Date))
            {
                throw new PayrollRuleException($"{day.Date:yyyy-MM-dd} is outside the pay period {input.Period}.");
            }

            if (!seen.Add(day.Date))
            {
                throw new PayrollRuleException($"There are two timesheet entries for {day.Date:yyyy-MM-dd}.");
            }

            var type = input.Calendar.Classify(day.Date);
            Validate(day, type);
            result.Add((day, type));
        }

        return result;
    }

    private static void Validate(WorkDay day, DayType type)
    {
        var date = $"{day.Date:yyyy-MM-dd}";
        if (day.RegularHours is < 0 or > HoursPerDay)
        {
            throw new PayrollRuleException($"{date}: regular hours are 0 to 8; record hours beyond 8 as overtime.");
        }

        if (day.OvertimeHours < 0 || day.NightHours < 0 || day.RegularHours + day.OvertimeHours > 24)
        {
            throw new PayrollRuleException($"{date}: hours can't be negative or add up to more than 24.");
        }

        if (day.NightHours > day.RegularHours + day.OvertimeHours)
        {
            throw new PayrollRuleException($"{date}: night hours can't be more than the hours worked.");
        }

        if (day.Absent && (type != DayType.OrdinaryWorkingDay || day.RegularHours + day.OvertimeHours > 0))
        {
            throw new PayrollRuleException($"{date}: an absence is a working day with no hours worked.");
        }
    }

    private static void Earnings(PayInput input, List<(WorkDay Day, DayType Type)> days, List<PayslipLine> lines)
    {
        var daily = DailyRate(input.MonthlyBasic);
        var hourly = HourlyRate(input.MonthlyBasic);

        lines.Add(new PayslipLine("BASIC", "Basic pay (half of the monthly salary)", LineKind.Earning, Money.Round(input.MonthlyBasic / 2)));

        var absences = days.Count(d => d.Day.Absent);
        if (absences > 0)
        {
            lines.Add(new PayslipLine("ABSENCE", "Unpaid absences", LineKind.Earning, -Money.Round(absences * daily), absences, daily));
        }

        foreach (var group in days.GroupBy(d => d.Type).OrderBy(g => g.Key))
        {
            var type = group.Key;
            var code = PremiumRates.Code(type);
            var label = PremiumRates.Label(type);
            var dayRate = PremiumRates.FirstEightHours(type);
            var regular = group.Sum(d => d.Day.RegularHours);
            var overtime = group.Sum(d => d.Day.OvertimeHours);
            var night = group.Sum(d => d.Day.NightHours);

            if (regular > 0 && type.IsRestDay())
            {
                // The monthly salary doesn't pay for rest days: the whole rate is added.
                AddHours(lines, $"WORK_{code}", $"Work on a {label} ({Percent(dayRate)})", regular, hourly * dayRate);
            }
            else if (regular > 0 && dayRate > 1)
            {
                // The salary already pays 100% for this day; only the premium is added.
                AddHours(lines, $"PREMIUM_{code}", $"Premium for work on a {label} (+{Percent(dayRate - 1)})", regular, hourly * (dayRate - 1));
            }

            var overtimeRate = PremiumRates.Overtime(type);
            AddHours(lines, $"OT_{code}", $"Overtime on a {label} ({Percent(overtimeRate)})", overtime, hourly * overtimeRate);

            // Simplification: one night differential rate per day type, based on the day's first-eight-hours rate.
            AddHours(lines, $"NIGHT_{code}", $"Night differential on a {label} (10% of {Percent(dayRate)})", night,
                hourly * dayRate * PremiumRates.NightDifferential);
        }
    }

    private static void AddHours(List<PayslipLine> lines, string code, string description, decimal hours, decimal rate)
    {
        if (hours > 0)
        {
            lines.Add(new PayslipLine(code, description, LineKind.Earning, Money.Round(hours * rate), hours, rate));
        }
    }

    private static void Contributions(PayInput input, List<PayslipLine> lines)
    {
        var salary = input.ContributionBase;
        var rates = input.Rates;
        var second = input.Period.IsSecondHalf;
        var sss = rates.Sss.Monthly(salary);
        var philHealth = rates.PhilHealth.Monthly(salary);
        var pagIbig = rates.PagIbig.Monthly(salary);

        lines.Add(new("SSS_EE", "SSS contribution", LineKind.Deduction, Money.HalfOfMonthly(sss.Employee, second)));
        lines.Add(new("PHIC_EE", "PhilHealth contribution", LineKind.Deduction, Money.HalfOfMonthly(philHealth.Employee, second)));
        lines.Add(new("HDMF_EE", "Pag-IBIG contribution", LineKind.Deduction, Money.HalfOfMonthly(pagIbig.Employee, second)));

        lines.Add(new("SSS_ER", "SSS contribution (employer)", LineKind.EmployerContribution, Money.HalfOfMonthly(sss.Employer, second)));
        lines.Add(new("SSS_EC", "SSS Employees' Compensation (employer)", LineKind.EmployerContribution,
            Money.HalfOfMonthly(rates.Sss.EcPremium(salary), second)));
        lines.Add(new("PHIC_ER", "PhilHealth contribution (employer)", LineKind.EmployerContribution, Money.HalfOfMonthly(philHealth.Employer, second)));
        lines.Add(new("HDMF_ER", "Pag-IBIG contribution (employer)", LineKind.EmployerContribution, Money.HalfOfMonthly(pagIbig.Employer, second)));
    }

    private static string Percent(decimal multiplier) => (multiplier * 100).ToString("0", CultureInfo.InvariantCulture) + "%";

    private static decimal Total(List<PayslipLine> lines, LineKind kind) => lines.Where(l => l.Kind == kind).Sum(l => l.Amount);
}
