using System.Globalization;
using Sahod.Domain.Calendar;
using Sahod.Domain.Timesheets;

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

    /// <summary>13th-month pay and other benefits are tax-free up to this amount a year (TRAIN law).</summary>
    public const decimal ThirteenthMonthExemption = 90_000m;

    public static decimal DailyRate(decimal monthlyBasic) => monthlyBasic * 12m / WorkingDaysPerYear;

    public static decimal HourlyRate(decimal monthlyBasic) => DailyRate(monthlyBasic) / HoursPerDay;

    /// <summary>
    /// Basic pay for the part of <paramref name="period"/> from <paramref name="from"/> to <paramref name="to"/>:
    /// half the monthly salary, times the share of the period's working days (days that are not rest days) in
    /// that range. A whole period is exactly half the salary. Using a share of the half, not the daily rate times
    /// the days, means a part period never pays more than a whole one (ADR-011).
    /// </summary>
    public static (decimal Amount, int Days, int PeriodDays) BasicFor(
        PayPeriod period, decimal monthlyBasic, IReadOnlySet<DayOfWeek> restDays, DateOnly from, DateOnly to)
    {
        var start = from > period.Start ? from : period.Start;
        var end = to < period.End ? to : period.End;
        var half = Money.Round(monthlyBasic / 2);
        var periodDays = WorkingDays(period.Start, period.End, restDays);
        if (start <= period.Start && end >= period.End)
        {
            return (half, periodDays, periodDays);
        }

        var days = start > end ? 0 : WorkingDays(start, end, restDays);
        return (Money.Round(monthlyBasic / 2 * days / periodDays), days, periodDays);
    }

    private static int WorkingDays(DateOnly from, DateOnly to, IReadOnlySet<DayOfWeek> restDays)
    {
        var count = 0;
        for (var d = from; d <= to; d = d.AddDays(1))
        {
            if (!restDays.Contains(d.DayOfWeek))
            {
                count++;
            }
        }

        return count;
    }

    public static ComputedPayslip Compute(PayInput input)
    {
        if (input.MonthlyBasic <= 0 || input.ContributionBase <= 0)
        {
            throw new PayrollRuleException("The monthly salary must be greater than zero.");
        }

        var days = Classify(input);
        var lines = new List<PayslipLine>();

        Earnings(input, days, lines);
        var exempt = ThirteenthMonth(input, lines);
        Contributions(input, lines);
        var taxable = Math.Max(0, Total(lines, LineKind.Earning) - exempt - Total(lines, LineKind.Deduction));
        if (input.EarlierInYear is { } year)
        {
            YearEndAdjustment(input, year, taxable, lines);
        }
        else
        {
            if (input.Period.Start.Month == 12 && input.Period.IsSecondHalf)
            {
                throw new PayrollRuleException("The second December run needs the year's earlier payslips, for the year-end tax adjustment.");
            }

            var tax = input.Rates.Withholding.TaxOn(taxable);
            if (tax > 0)
            {
                lines.Add(new PayslipLine("TAX", "Withholding tax", LineKind.Deduction, tax, Quantity: taxable));
            }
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

            if (day.Date < input.HiredOn || day.Date > input.EndedOn)
            {
                throw new PayrollRuleException($"{day.Date:yyyy-MM-dd} is outside the employee's employment.");
            }

            if (!seen.Add(day.Date))
            {
                throw new PayrollRuleException($"There are two timesheet entries for {day.Date:yyyy-MM-dd}.");
            }

            var type = input.Calendar.Classify(day.Date);
            TimesheetRules.Check(day, type);
            result.Add((day, type));
        }

        return result;
    }

    private static void Earnings(PayInput input, List<(WorkDay Day, DayType Type)> days, List<PayslipLine> lines)
    {
        var daily = DailyRate(input.MonthlyBasic);
        var hourly = HourlyRate(input.MonthlyBasic);

        var from = input.HiredOn ?? input.Period.Start;
        var to = input.EndedOn ?? input.Period.End;
        var (basic, worked, periodDays) = BasicFor(input.Period, input.MonthlyBasic, input.Calendar.RestDays, from, to);
        if (worked == periodDays)
        {
            lines.Add(new PayslipLine("BASIC", "Basic pay (half of the monthly salary)", LineKind.Earning, basic));
        }
        else
        {
            var why = from > input.Period.Start ? $"joined {from:yyyy-MM-dd}" : $"left {to:yyyy-MM-dd}";
            if (from > input.Period.Start && to < input.Period.End)
            {
                why = $"joined {from:yyyy-MM-dd}, left {to:yyyy-MM-dd}";
            }

            lines.Add(new PayslipLine("BASIC", $"Basic pay for {worked} of {periodDays} working days ({why})", LineKind.Earning, basic,
                worked, input.MonthlyBasic / 2 / periodDays));
        }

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
            label = ("aeiou".Contains(label[0], StringComparison.Ordinal) ? "an " : "a ") + label; // "an ordinary working day"
            var dayRate = PremiumRates.FirstEightHours(type);
            var regular = group.Sum(d => d.Day.RegularHours);
            var overtime = group.Sum(d => d.Day.OvertimeHours);
            var night = group.Sum(d => d.Day.NightHours);

            if (regular > 0 && type.IsRestDay())
            {
                // The monthly salary doesn't pay for rest days: the whole rate is added.
                AddHours(lines, $"WORK_{code}", $"Work on {label} ({Percent(dayRate)})", regular, hourly * dayRate);
            }
            else if (regular > 0 && dayRate > 1)
            {
                // The salary already pays 100% for this day; only the premium is added.
                AddHours(lines, $"PREMIUM_{code}", $"Premium for work on {label} (+{Percent(dayRate - 1)})", regular, hourly * (dayRate - 1));
            }

            var overtimeRate = PremiumRates.Overtime(type);
            AddHours(lines, $"OT_{code}", $"Overtime on {label} ({Percent(overtimeRate)})", overtime, hourly * overtimeRate);

            // Simplification: one night differential rate per day type, based on the day's first-eight-hours rate.
            AddHours(lines, $"NIGHT_{code}", $"Night differential on {label} (10% of {Percent(dayRate)})", night,
                hourly * dayRate * PremiumRates.NightDifferential);
        }
    }

    /// <summary>
    /// The year-end adjustment (ADR-012): the year's tax on all of the year's taxable pay with this employer, from
    /// the annual table, less what earlier runs withheld. A positive difference is withheld; a negative one is
    /// refunded as a negative TAX line, which also lowers the month's tax remittance, as the BIR allows.
    /// </summary>
    private static void YearEndAdjustment(PayInput input, YearToDate earlier, decimal taxable, List<PayslipLine> lines)
    {
        if (earlier.TaxablePay < 0 || earlier.TaxWithheld < 0)
        {
            throw new PayrollRuleException("The year's earlier taxable pay and tax withheld can't be negative.");
        }

        var year = input.Period.Start.Year;
        var yearTaxable = earlier.TaxablePay + taxable;
        var yearTax = input.Rates.AnnualIncomeTax.TaxOn(yearTaxable);
        var difference = yearTax - earlier.TaxWithheld;
        if (difference == 0)
        {
            return;
        }

        var description = difference > 0
            ? string.Create(CultureInfo.InvariantCulture, $"Withholding tax (year-end: {yearTax:N2} due for {year} less {earlier.TaxWithheld:N2} withheld)")
            : string.Create(CultureInfo.InvariantCulture, $"Tax refund (year-end: {yearTax:N2} due for {year}, {earlier.TaxWithheld:N2} withheld)");
        lines.Add(new PayslipLine("TAX", description, LineKind.Deduction, difference, Quantity: yearTaxable));
    }

    /// <summary>Adds the 13th-month line in the second December run; returns its tax-free part.</summary>
    private static decimal ThirteenthMonth(PayInput input, List<PayslipLine> lines)
    {
        var due = input.Period.Start.Month == 12 && input.Period.IsSecondHalf;
        if (!due)
        {
            return input.BasicEarnedEarlierInYear is null
                ? 0
                : throw new PayrollRuleException("13th-month pay is paid only in the second December run.");
        }

        if (input.BasicEarnedEarlierInYear is not { } earlier || earlier < 0)
        {
            throw new PayrollRuleException("The second December run needs the basic pay earned earlier in the year, for the 13th-month pay.");
        }

        var thisRun = lines.Where(l => l.Code is "BASIC" or "ABSENCE").Sum(l => l.Amount);
        var basicForYear = earlier + thisRun;
        var amount = Money.Round(basicForYear / 12);
        if (amount <= 0)
        {
            return 0;
        }

        lines.Add(new PayslipLine("THIRTEENTH", string.Create(CultureInfo.InvariantCulture,
            $"13th-month pay (1/12 of {basicForYear:N2} basic pay in {input.Period.Start.Year})"), LineKind.Earning, amount, Quantity: basicForYear));
        return Math.Min(amount, ThirteenthMonthExemption);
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
        var sss = rates.Sss.Monthly(salary);
        var philHealth = rates.PhilHealth.Monthly(salary);
        var pagIbig = rates.PagIbig.Monthly(salary);
        var earlier = input.EarlierInMonth;
        var share = Share(input);

        lines.Add(new("SSS_EE", "SSS contribution", LineKind.Deduction, share(sss.Employee, earlier?.SssEmployee)));
        lines.Add(new("PHIC_EE", "PhilHealth contribution", LineKind.Deduction, share(philHealth.Employee, earlier?.PhilHealthEmployee)));
        lines.Add(new("HDMF_EE", "Pag-IBIG contribution", LineKind.Deduction, share(pagIbig.Employee, earlier?.PagIbigEmployee)));

        lines.Add(new("SSS_ER", "SSS contribution (employer)", LineKind.EmployerContribution, share(sss.Employer, earlier?.SssEmployer)));
        lines.Add(new("SSS_EC", "SSS Employees' Compensation (employer)", LineKind.EmployerContribution,
            share(rates.Sss.EcPremium(salary), earlier?.SssEc)));
        lines.Add(new("PHIC_ER", "PhilHealth contribution (employer)", LineKind.EmployerContribution, share(philHealth.Employer, earlier?.PhilHealthEmployer)));
        lines.Add(new("HDMF_ER", "Pag-IBIG contribution (employer)", LineKind.EmployerContribution, share(pagIbig.Employer, earlier?.PagIbigEmployer)));
    }

    /// <summary>
    /// How much of a monthly contribution this run deducts (ADR-006, ADR-011). The month's first run takes half,
    /// rounded down, or all of it if the employee leaves before the second run. The second run takes what the
    /// first run did not: the monthly amount less what the approved first-half payslip deducted, or less the
    /// first run's half if there is no approved payslip yet, or all of it if the employee joined in the second half.
    /// </summary>
    private static Func<decimal, decimal?, decimal> Share(PayInput input)
    {
        var period = input.Period;
        if (!period.IsSecondHalf)
        {
            var staysForSecondRun = input.EndedOn is null || input.EndedOn >= period.End.AddDays(1);
            return (monthly, _) => staysForSecondRun ? Money.HalfOfMonthly(monthly, secondHalf: false) : monthly;
        }

        var inFirstRun = input.HiredOn is null || input.HiredOn < period.Start;
        return (monthly, earlier) => earlier is { } taken
            ? Math.Max(0, monthly - taken)
            : inFirstRun ? Money.HalfOfMonthly(monthly, secondHalf: true) : monthly;
    }

    private static string Percent(decimal multiplier) => (multiplier * 100).ToString("0", CultureInfo.InvariantCulture) + "%";

    private static decimal Total(List<PayslipLine> lines, LineKind kind) => lines.Where(l => l.Kind == kind).Sum(l => l.Amount);
}
