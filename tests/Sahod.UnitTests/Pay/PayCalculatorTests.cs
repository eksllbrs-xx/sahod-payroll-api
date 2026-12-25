using Sahod.Domain;
using Sahod.Domain.Calendar;
using Sahod.Domain.Pay;
using Sahod.Domain.Rates;

namespace Sahod.UnitTests.Pay;

/// <summary>
/// Hand-computed payslips. A salary of 26,100 gives round rates: daily 26,100 × 12 ÷ 261 = 1,200, hourly 150.
/// June 2026: the 1st is a Monday, Saturdays are the 6th and 13th, Sundays the 7th and 14th, and the 12th
/// (Independence Day, a Friday) is a regular holiday.
/// </summary>
public class PayCalculatorTests
{
    private const decimal Salary = 26_100m;
    private static readonly PayPeriod FirstHalfOfJune = PayPeriod.StartingOn(new DateOnly(2026, 6, 1));
    private static readonly PayPeriod SecondHalfOfJune = PayPeriod.StartingOn(new DateOnly(2026, 6, 16));

    private static DateOnly June(int day) => new(2026, 6, day);

    private static WorkCalendar CalendarWith(params (int Day, HolidayKind Kind)[] holidays) =>
        new(WorkCalendar.Weekend, holidays.ToDictionary(h => June(h.Day), h => h.Kind));

    private static ComputedPayslip Compute(
        IReadOnlyList<WorkDay>? days = null,
        WorkCalendar? calendar = null,
        PayPeriod? period = null,
        decimal salary = Salary,
        decimal? contributionBase = null) =>
        PayCalculator.Compute(new PayInput(
            period ?? FirstHalfOfJune,
            salary,
            contributionBase ?? salary,
            calendar ?? CalendarWith(),
            days ?? [],
            PublishedRates.Current));

    [Fact]
    public void Daily_and_hourly_rates_use_the_261_day_factor()
    {
        Assert.Equal(1_200m, PayCalculator.DailyRate(Salary));
        Assert.Equal(150m, PayCalculator.HourlyRate(Salary));
    }

    [Fact]
    public void A_plain_period_pays_half_the_salary_less_contributions_and_tax()
    {
        var payslip = Compute();

        Assert.Equal(13_050m, payslip.Line("BASIC")!.Amount);
        Assert.Equal(650m, payslip.Line("SSS_EE")!.Amount);       // half of 5% × 26,000
        Assert.Equal(326.25m, payslip.Line("PHIC_EE")!.Amount);   // half of 652.50
        Assert.Equal(100m, payslip.Line("HDMF_EE")!.Amount);      // half of 200
        // Taxable 13,050 − 1,076.25 = 11,973.75; tax 15% × (11,973.75 − 10,417) = 233.5125.
        Assert.Equal(11_973.75m, payslip.TaxablePay);
        Assert.Equal(233.51m, payslip.Line("TAX")!.Amount);
        Assert.Equal(11_740.24m, payslip.Net);
    }

    [Fact]
    public void Employer_contributions_are_listed_but_not_deducted()
    {
        var payslip = Compute();

        Assert.Equal(1_300m, payslip.Line("SSS_ER")!.Amount);
        Assert.Equal(15m, payslip.Line("SSS_EC")!.Amount);        // half of 30
        Assert.Equal(326.25m, payslip.Line("PHIC_ER")!.Amount);
        Assert.Equal(100m, payslip.Line("HDMF_ER")!.Amount);
        Assert.Equal(1_741.25m, payslip.EmployerContributions);
        Assert.Equal(payslip.Gross - payslip.Deductions, payslip.Net);
    }

    [Fact]
    public void Overtime_and_night_hours_on_an_ordinary_day()
    {
        var payslip = Compute([new WorkDay(June(2), RegularHours: 8, OvertimeHours: 2, NightHours: 3)]);

        Assert.Equal(375m, payslip.Line("OT_ORDINARY")!.Amount);    // 2 × 150 × 125%
        Assert.Equal("Overtime on an ordinary working day (125%)", payslip.Line("OT_ORDINARY")!.Description);
        Assert.Equal(45m, payslip.Line("NIGHT_ORDINARY")!.Amount);  // 3 × 150 × 10%
        Assert.Null(payslip.Line("PREMIUM_ORDINARY"));              // the salary pays the first 8 hours
        Assert.Equal(13_470m, payslip.Gross);
    }

    [Theory]
    [InlineData(6, null, "WORK_REST", 1_560, "OT_REST", 253.50)]                                     // 130%, 169%
    [InlineData(3, HolidayKind.SpecialNonWorking, "PREMIUM_SPECIAL", 360, "OT_SPECIAL", 253.50)]     // +30%, 169%
    [InlineData(14, HolidayKind.SpecialNonWorking, "WORK_SPECIAL_REST", 1_800, "OT_SPECIAL_REST", 292.50)] // 150%, 195%
    [InlineData(12, HolidayKind.Regular, "PREMIUM_HOLIDAY", 1_200, "OT_HOLIDAY", 390)]               // +100%, 260%
    [InlineData(13, HolidayKind.Regular, "WORK_HOLIDAY_REST", 3_120, "OT_HOLIDAY_REST", 507)]        // 260%, 338%
    public void Eight_hours_and_one_hour_overtime_on_each_kind_of_day(
        int day, HolidayKind? holiday, string workCode, decimal workAmount, string overtimeCode, decimal overtimeAmount)
    {
        var calendar = holiday is { } kind ? CalendarWith((day, kind)) : CalendarWith();

        var payslip = Compute([new WorkDay(June(day), RegularHours: 8, OvertimeHours: 1)], calendar);

        Assert.Equal(workAmount, payslip.Line(workCode)!.Amount);
        Assert.Equal(overtimeAmount, payslip.Line(overtimeCode)!.Amount);
        Assert.Equal(13_050m + workAmount + overtimeAmount, payslip.Gross);
    }

    [Fact]
    public void Night_differential_on_a_regular_holiday_is_10_percent_of_the_holiday_rate()
    {
        var payslip = Compute([new WorkDay(June(12), RegularHours: 8, NightHours: 2)], CalendarWith((12, HolidayKind.Regular)));

        Assert.Equal(60m, payslip.Line("NIGHT_HOLIDAY")!.Amount); // 2 × 150 × 200% × 10%
    }

    [Fact]
    public void A_regular_holiday_not_worked_is_still_paid_by_the_salary()
    {
        var payslip = Compute(calendar: CalendarWith((12, HolidayKind.Regular)));

        Assert.Equal(13_050m, payslip.Gross);
    }

    [Fact]
    public void Hours_of_the_same_kind_are_added_into_one_line()
    {
        var payslip = Compute([new WorkDay(June(6), 8, 1), new WorkDay(June(7), 4, 0)]);

        var line = payslip.Line("WORK_REST")!;
        Assert.Equal(12m, line.Quantity);
        Assert.Equal(195m, line.Rate);       // 150 × 130%
        Assert.Equal(2_340m, line.Amount);
        Assert.Equal("Work on a rest day (130%)", line.Description);
    }

    [Fact]
    public void An_absence_deducts_one_daily_rate()
    {
        var payslip = Compute([new WorkDay(June(2), 0, Absent: true), new WorkDay(June(3), 0, Absent: true)]);

        var line = payslip.Line("ABSENCE")!;
        Assert.Equal(-2_400m, line.Amount);
        Assert.Equal(2m, line.Quantity);
        Assert.Equal(10_650m, payslip.Gross);
    }

    [Fact]
    public void Each_line_is_rounded_once_from_unrounded_rates()
    {
        // 25,000 × 12 ÷ 261 ÷ 8 = 143.678160… per hour; 1 hour at 125% = 179.597701… → 179.60.
        var payslip = Compute([new WorkDay(June(2), 8, OvertimeHours: 1)], salary: 25_000m);

        var line = payslip.Line("OT_ORDINARY")!;
        Assert.Equal(179.60m, line.Amount);
        Assert.Equal(25_000m * 12 / 261 / 8 * 1.25m, line.Rate);
        Assert.Equal(payslip.Lines.Where(l => l.Kind == LineKind.Earning).Sum(l => l.Amount), payslip.Gross);
    }

    [Fact]
    public void Contributions_of_a_month_add_up_across_its_two_runs()
    {
        // PhilHealth on 25,555: 1,277.75 a month, employee share 638.87.
        var first = Compute(salary: 25_555m);
        var second = Compute(salary: 25_555m, period: SecondHalfOfJune);

        Assert.Equal(319.43m, first.Line("PHIC_EE")!.Amount);
        Assert.Equal(319.44m, second.Line("PHIC_EE")!.Amount);
    }

    [Fact]
    public void Contributions_use_the_contribution_base_not_the_current_salary()
    {
        // A raise to 30,000 from the 16th: contributions stay on the salary of the month's first day.
        var payslip = Compute(period: SecondHalfOfJune, salary: 30_000m, contributionBase: Salary);

        Assert.Equal(15_000m, payslip.Line("BASIC")!.Amount);
        Assert.Equal(650m, payslip.Line("SSS_EE")!.Amount);
    }

    [Fact]
    public void Low_pay_has_no_withholding_tax_line()
    {
        var payslip = Compute(salary: 20_000m);

        Assert.Null(payslip.Line("TAX"));
    }

    [Fact]
    public void Deductions_above_gross_pay_are_refused()
    {
        // Ten absences (every working day but the holiday) leave 13,050 − 12,000 = 1,050, less than the contributions.
        var absences = FirstHalfOfJune.Dates()
            .Where(d => d.DayOfWeek is not (DayOfWeek.Saturday or DayOfWeek.Sunday) && d != June(12))
            .Select(d => new WorkDay(d, 0, Absent: true))
            .ToList();

        var error = Assert.Throws<PayrollRuleException>(() => Compute(absences, CalendarWith((12, HolidayKind.Regular))));
        Assert.Contains("more than gross pay", error.Message, StringComparison.Ordinal);
    }

    public static TheoryData<WorkDay, string> InvalidDays => new()
    {
        { new WorkDay(June(16), 8), "outside the pay period" },
        { new WorkDay(June(2), 9), "record hours beyond 8 as overtime" },
        { new WorkDay(June(2), 8, OvertimeHours: -1), "can't be negative" },
        { new WorkDay(June(2), 8, OvertimeHours: 17), "more than 24" },
        { new WorkDay(June(2), 4, NightHours: 5), "night hours" },
        { new WorkDay(June(6), 0, Absent: true), "an absence is a working day" },
        { new WorkDay(June(2), 4, Absent: true), "an absence is a working day" },
    };

    [Theory]
    [MemberData(nameof(InvalidDays))]
    public void Refuses_impossible_timesheet_entries(WorkDay day, string expectedMessage)
    {
        var error = Assert.Throws<PayrollRuleException>(() => Compute([day]));
        Assert.Contains(expectedMessage, error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Refuses_two_entries_for_one_date() =>
        Assert.Throws<PayrollRuleException>(() => Compute([new WorkDay(June(2), 8), new WorkDay(June(2), 4)]));

    private static readonly PayPeriod SecondHalfOfDecember = PayPeriod.StartingOn(new DateOnly(2026, 12, 16));

    private static ComputedPayslip December(decimal earlier, YearToDate? year = null) => PayCalculator.Compute(new PayInput(
        SecondHalfOfDecember, Salary, Salary, new WorkCalendar(WorkCalendar.Weekend, new Dictionary<DateOnly, HolidayKind>()), [],
        PublishedRates.Current, earlier, EarlierInYear: year ?? new YearToDate(0, 0)));

    // A whole year at 26,100: each of the 23 earlier runs had 11,973.75 taxable pay and withheld 233.51
    // (15% of the excess over 10,417 on the semi-monthly table).
    private static readonly YearToDate FullYear = new(23 * 11_973.75m, 23 * 233.51m);

    [Fact]
    public void The_year_end_adjustment_withholds_the_years_tax_less_what_was_withheld()
    {
        // 275,396.25 + 11,973.75 = 287,370.00 taxable for the year: 15% of the excess over 250,000 is 5,605.50.
        // 5,370.73 was withheld already, so this run withholds 234.77, not the usual 233.51.
        var tax = December(earlier: 23 * 13_050m, FullYear).Line("TAX")!;

        Assert.Equal(234.77m, tax.Amount);
        Assert.Equal(287_370m, tax.Quantity);
        Assert.Equal("Withholding tax (year-end: 5,605.50 due for 2026 less 5,370.73 withheld)", tax.Description);
    }

    [Fact]
    public void Tax_withheld_beyond_the_years_tax_is_refunded()
    {
        var payslip = December(earlier: 23 * 13_050m, new YearToDate(23 * 11_973.75m, 6_000m));

        var tax = payslip.Line("TAX")!;
        Assert.Equal(-394.50m, tax.Amount); // 5,605.50 − 6,000
        Assert.StartsWith("Tax refund", tax.Description);
        Assert.Equal(payslip.Gross - 1_076.25m + 394.50m, payslip.Net); // contributions 650 + 326.25 + 100
    }

    [Fact]
    public void No_tax_line_when_the_year_was_withheld_exactly()
    {
        Assert.Null(December(earlier: 23 * 13_050m, new YearToDate(23 * 11_973.75m, 5_605.50m)).Line("TAX"));
    }

    [Fact]
    public void A_leaver_with_a_year_under_250000_gets_back_everything_withheld()
    {
        // Nine full runs (107,763.75 taxable, 2,101.59 withheld), then leaving 10 June: 8 of 11 working days,
        // 9,490.91 less the whole month's contributions (2,152.50). The year's tax on 115,102.16 is zero.
        var payslip = PayCalculator.Compute(new PayInput(FirstHalfOfJune, Salary, Salary, CalendarWith(), [], PublishedRates.Current,
            EndedOn: June(10), EarlierInYear: new YearToDate(9 * 11_973.75m, 9 * 233.51m)));

        Assert.Equal(-2_101.59m, payslip.Line("TAX")!.Amount);
        Assert.Equal(9_440.00m, payslip.Net); // 9,490.91 − 2,152.50 + 2,101.59
    }

    [Fact]
    public void The_second_December_run_needs_the_years_earlier_payslips()
    {
        var error = Assert.Throws<PayrollRuleException>(() => PayCalculator.Compute(new PayInput(
            SecondHalfOfDecember, Salary, Salary, CalendarWith(), [], PublishedRates.Current, BasicEarnedEarlierInYear: 0m)));

        Assert.Contains("year-end tax adjustment", error.Message);
    }

    [Fact]
    public void The_second_December_run_adds_a_twelfth_of_the_years_basic_pay_tax_free()
    {
        // 23 earlier runs of 13,050 plus this one: 313,200 for the year, a twelfth of it is 26,100.
        var payslip = December(earlier: 23 * 13_050m);

        Assert.Equal(26_100m, payslip.Line("THIRTEENTH")!.Amount);
        Assert.Equal(13_050m + 26_100m, payslip.Gross);
        Assert.Equal(11_973.75m, payslip.TaxablePay); // the same as a normal run: all of it is under 90,000
    }

    [Fact]
    public void Thirteenth_month_pay_above_90000_is_taxable()
    {
        // 1,186,950 + 13,050 = 1,200,000 for the year: 100,000, of which 10,000 is taxable.
        var payslip = December(earlier: 1_186_950m);

        Assert.Equal(100_000m, payslip.Line("THIRTEENTH")!.Amount);
        Assert.Equal(11_973.75m + 10_000m, payslip.TaxablePay);
    }

    [Fact]
    public void Thirteenth_month_pay_belongs_only_in_the_second_December_run()
    {
        Assert.Null(Compute().Line("THIRTEENTH"));
        Assert.Throws<PayrollRuleException>(() => PayCalculator.Compute(new PayInput(
            FirstHalfOfJune, Salary, Salary, CalendarWith(), [], PublishedRates.Current, BasicEarnedEarlierInYear: 1_000m)));
        var missing = Assert.Throws<PayrollRuleException>(() => December(earlier: -1));
        Assert.Contains("13th-month", missing.Message);
    }

    private static ComputedPayslip Partial(
        PayPeriod period, DateOnly? hiredOn = null, DateOnly? endedOn = null, MonthContributions? earlier = null, IReadOnlyList<WorkDay>? days = null) =>
        PayCalculator.Compute(new PayInput(period, Salary, Salary, CalendarWith(), days ?? [], PublishedRates.Current,
            HiredOn: hiredOn, EndedOn: endedOn, EarlierInMonth: earlier));

    [Fact]
    public void A_joiner_is_paid_the_share_of_the_periods_working_days()
    {
        // 1-15 June has 11 working days; joining Monday 8 June leaves 6 of them: 13,050 × 6 / 11.
        var payslip = Partial(FirstHalfOfJune, hiredOn: June(8));

        var basic = payslip.Line("BASIC")!;
        Assert.Equal(7_118.18m, basic.Amount);
        Assert.Equal(6m, basic.Quantity);
        Assert.Equal("Basic pay for 6 of 11 working days (joined 2026-06-08)", basic.Description);
        Assert.Equal(650m, payslip.Line("SSS_EE")!.Amount); // still in the second run: half of the month
    }

    [Fact]
    public void A_leaver_in_the_first_half_pays_the_whole_months_contributions_in_it()
    {
        // Leaving Wednesday 10 June: 8 of 11 working days, and there is no second run to take the other half.
        var payslip = Partial(FirstHalfOfJune, endedOn: June(10));

        Assert.Equal(9_490.91m, payslip.Line("BASIC")!.Amount);
        Assert.Equal(1_300m, payslip.Line("SSS_EE")!.Amount);
        Assert.Equal(652.50m, payslip.Line("PHIC_EE")!.Amount);
        Assert.Equal(200m, payslip.Line("HDMF_EE")!.Amount);
    }

    [Fact]
    public void A_joiner_in_the_second_half_pays_the_whole_months_contributions_in_it()
    {
        // 16-30 June has 11 working days; joining Monday 22 June leaves 7: 13,050 × 7 / 11.
        var payslip = Partial(SecondHalfOfJune, hiredOn: June(22));

        Assert.Equal(8_304.55m, payslip.Line("BASIC")!.Amount);
        Assert.Equal(1_300m, payslip.Line("SSS_EE")!.Amount);
    }

    [Fact]
    public void The_second_run_takes_what_the_first_run_did_not()
    {
        // The first run deducted less than half (say its base was lower): the second makes up the month.
        var earlier = new MonthContributions(500m, 1_000m, 15m, 300m, 300m, 100m, 100m);

        var payslip = Partial(SecondHalfOfJune, earlier: earlier);

        Assert.Equal(800m, payslip.Line("SSS_EE")!.Amount);   // 1,300 − 500
        Assert.Equal(352.50m, payslip.Line("PHIC_EE")!.Amount); // 652.50 − 300
        Assert.Equal(100m, payslip.Line("HDMF_EE")!.Amount);  // 200 − 100
        Assert.Equal(1_600m, payslip.Line("SSS_ER")!.Amount);  // 2,600 − 1,000
    }

    [Fact]
    public void A_part_period_never_pays_more_than_a_whole_one()
    {
        // 1 August 2026 is a Saturday: joining Monday 3 August misses no working day, so it is a whole period.
        var august = PayPeriod.StartingOn(new DateOnly(2026, 8, 1));
        var payslip = PayCalculator.Compute(new PayInput(august, Salary, Salary,
            new WorkCalendar(WorkCalendar.Weekend, new Dictionary<DateOnly, HolidayKind>()), [], PublishedRates.Current,
            HiredOn: new DateOnly(2026, 8, 3)));

        Assert.Equal(13_050m, payslip.Line("BASIC")!.Amount);
        Assert.Equal("Basic pay (half of the monthly salary)", payslip.Line("BASIC")!.Description);
    }

    [Fact]
    public void Timesheet_days_outside_the_employment_are_refused()
    {
        var error = Assert.Throws<PayrollRuleException>(() =>
            Partial(FirstHalfOfJune, hiredOn: June(8), days: [new WorkDay(June(3), 8)]));

        Assert.Contains("outside the employee's employment", error.Message);
    }

    [Fact]
    public void The_same_inputs_always_give_the_same_payslip()
    {
        WorkDay[] days = [new(June(2), 8, 2, 3), new(June(6), 8, 1)];

        Assert.Equal(Compute(days).Lines, Compute(days).Lines);
    }
}
