# Design decisions

Short records of the decisions that shape Sahod, why they were made and what they cost.

## ADR-001: The pay rules live in a pure calculator

**Context.** Payroll logic tends to spread across controllers, SQL and spreadsheets until nobody can say which rule produced a number. The rules here (premiums by day type, contribution brackets, the tax table) are exactly the part that must be right and that changes when the law changes.

**Decision.** `Sahod.Domain` has no I/O. `PayCalculator.Compute` takes an employee's salary, the classified days of the period with their hours, and the rate tables in effect, and returns a list of payslip lines. The API loads the inputs, calls it, and saves the result.

**Consequences.** Almost every rule is tested with fast unit tests built from hand-computed payslips; the integration tests only have to show that the right inputs reach the calculator and that the results are saved and locked correctly. The price is a translation step between database rows and calculator inputs.

## ADR-002: Money is `decimal`, rounded once per line

**Context.** Pay is full of divisions (× 12 ÷ 261, ÷ 8, ÷ 2) that do not come out even. Rounding at different steps produces payslips whose lines don't add up to their totals, or that differ by a centavo between two runs of the same data.

**Decision.** Rates (daily, hourly) are kept unrounded. Each payslip line is computed from unrounded inputs and rounded once to centavos, half away from zero. Gross, deductions and net are sums of the rounded lines.

**Consequences.** A payslip always adds up exactly, and the same inputs always give the same payslip. A line's amount can differ by a centavo from what a spreadsheet that rounds the hourly rate first would show; the tests document the convention.

## ADR-003: Statutory rates are dated, immutable data

**Context.** SSS, PhilHealth, Pag-IBIG and BIR change their tables every year or two, sometimes on dates that are not the first of a year. If the rates were constants in code, a change would need a release, and recomputing an old period would silently use new rates.

**Decision.** Each table version is a row in `rate_tables` with its kind, an effective date and its brackets as JSON. Versions are validated by the domain when added and are never updated. A pay run uses, for each kind, the latest version effective on the period's last day, and records in `pay_run_rate_tables` which versions it used.

**Consequences.** A new table is a data change an administrator can make ahead of time. Old runs can always be explained with the rates they used. JSON keeps four differently shaped tables in one place; the cost is that the database can't check the brackets' shape, so the domain validation is the guard and is unit-tested.

## ADR-004: Approval by a second person, and approved runs are read-only in the database

**Context.** The classic payroll fraud is one person preparing and paying their own run. The classic payroll accident is a recompute after payment that quietly changes what was already paid.

**Decision.** A user with the approver role approves a run; the API refuses it if they prepared it (`403`), and a CHECK constraint (`ApprovedBy <> PreparedBy`) refuses it in the database too. After approval, timesheets, salaries, holidays and rate tables that would affect the period can't be changed through the API (`409`). In the database, triggers reject any change to an approved `pay_runs` row and any insert, update or delete of the `payslips`, `payslip_lines` and `pay_run_rate_tables` rows of an approved run.

**Consequences.** A small company needs at least two staff accounts to finish a run; that is the point. Corrections go into a later run, which is how payroll is corrected in practice anyway. The triggers are MySQL-specific and are created by a migration; integration tests prove they fire.

## ADR-005: Lock the pay-run row before changing it

**Context.** Recompute replaces all payslips of a run; approve freezes them. If both happen at once, an approval could freeze a half-replaced set. My other projects (OrderFlow ADR-009, ClinicBook ADR-007) also showed that concurrent updates that insert child rows can deadlock in MySQL and surface as `500`s.

**Decision.** Recompute, approve and discard run in a transaction that starts with `SELECT … FOR UPDATE` on the pay-run row and then re-reads its status. A `Version` concurrency token stays as a second guard.

**Consequences.** Actions on one run happen one after another; the loser sees the new status and gets `409`. Race tests with simultaneous approvals and an approval racing a recompute show it.

## ADR-006: Contributions on the monthly basic salary, half in each run

**Context.** The agencies define contributions per month, but pay is semi-monthly. Employers choose between deducting everything in one cutoff and splitting it.

**Decision.** Each contribution is computed on the monthly basic salary in effect on the **first day of the month** and deducted half in each of the month's two runs (the first run takes the half rounded down to the centavo, the second takes the rest, so the month adds up). Overtime and premiums don't change the contribution base in v1.

**Consequences.** Net pay is even across the month, and the remittance report for a month is the sum of its two runs. A raise from the 16th raises that period's basic pay at once but the contributions only from the next month; using one base per month is what keeps the two halves consistent. The calculator takes the contribution base as a separate input, and a unit test covers the raise-on-the-16th case.

## ADR-007: Short-lived access tokens only, no refresh tokens

**Context.** ClinicBook, my earlier project, has rotating refresh tokens with reuse detection, because patients stay signed in on their phones for weeks. Sahod's users are a few staff members working a payroll session at a desk, and the data is salaries.

**Decision.** Sign-in returns a JWT access token valid for 60 minutes (configurable from 5 to 480), with the role in it. There are no refresh tokens: after an hour the user signs in again. Sign-in is rate-limited per client address, and five failures in a row lock the account for 15 minutes. Every failure gets the same message, so sign-in doesn't reveal which emails have accounts. Accounts are created by an administrator; there is no self-registration.

**Consequences.** Less code and fewer tables, and a stolen token is useful for an hour at most. A token can't be revoked before it expires: removing someone's access takes effect at their next sign-in. For a small internal tool that is an acceptable trade; a bigger deployment would add refresh tokens or a token deny-list.

## ADR-008: Store `DateOnly` through a value converter

**Context.** Dates without times are everywhere here: hire dates, salary start dates, holidays, timesheet days. EF Core maps `DateOnly` to a MySQL `DATE` column, but MySql.EntityFrameworkCore 10.0.12 reads the column back as a `DateTime`, and every query that loads an employee failed with `InvalidCastException`. ClinicBook hit the same bug with `TimeOnly` (its ADR-003).

**Decision.** A convention converts `DateOnly` (and `DateOnly?`) to `DateTime` at midnight, keeping the column type `DATE`.

**Consequences.** The domain keeps using `DateOnly`, and the database still stores plain dates, so check constraints and indexes work as before; the migration didn't change. Every integration test that reads an employee covers it; removing the converter makes most of them fail with the cast error.

## ADR-009: Approve only what was computed, and close approved periods under a lock

**Context.** Between preparing a run and approving it, someone can still correct a timesheet. Without a check, the approver would approve payslips that no longer match the timesheets. The reverse race matters too: a timesheet edit that commits just after an approval changes the inputs of a run that is already final.

**Decision.**
- When payslips are computed, the run stores a SHA-256 fingerprint of everything they came from: each employee's salary, contribution base, rest days and timesheet days, the period's holidays, the rate table versions, and the exclusions. Approval computes the fingerprint again, under the run's row lock (ADR-005), and refuses with `409` ("recompute, check, then approve") if it differs.
- Every change to a timesheet, salary, holiday or rate table first reads the approved runs it could affect with `SELECT … FOR SHARE`, in the same transaction as the change. If the change commits first, the approval waits for it on the row lock and then sees a different fingerprint. If the approval commits first, the change waits and then sees an approved run, and gets `409`.
- Preparing a run first inserts the run row on its own, so a second prepare of the same period fails at once on the unique index with `409`. Only then are the payslips computed, under the run's row lock.

**Consequences.** An approved run always matches its inputs, and the race tests prove it both ways: they run an edit against an approval in twelve rounds, staggered so that each side wins some rounds, and require both outcomes to occur. Taking out `FOR SHARE` makes them fail. The first version of "prepare" computed the payslips in the same transaction as the claim. Five simultaneous prepares then deadlocked: deleting a new run's non-existent payslips still takes range locks in MySQL, and two transactions then inserted into each other's ranges. The race tests caught it, and splitting the claim from the computation fixed it. This is the same lesson as OrderFlow's ADR-009 and ClinicBook's ADR-007. If computing fails after the claim, for example because 13th-month pay must wait for the year's earlier runs, the empty claim is deleted before the error is returned, so the period can be prepared again.

## ADR-010: 13th-month pay from approved payslips, and reports only from finished data

**Context.** The 13th-month pay is a twelfth of the basic salary earned in the year (PD 851), paid by 24 December. It depends on every earlier run of the year. The remittance report covers a month, but each month's contributions are split across its two runs (ADR-006).

**Decision.**
- The second December run adds a `THIRTEENTH` line: a twelfth of the basic pay less absences on the employee's approved payslips of the year, plus this run's. The calculator stays pure: the service adds up the earlier basic pay and passes it in, and the total is part of the inputs fingerprint (ADR-009).
- Computing that run is refused (`409`) while any earlier run of the year is still a draft, because its basic pay would be left out.
- Up to ₱90,000 of it is tax-free (TRAIN law); any excess is added to that run's taxable pay. There is no year-end annualization of tax: v1 withholds per period (requirements §8).
- The remittance report refuses (`409`) until both runs of the month are approved, since half a month's contributions is the wrong amount to remit.
- Employees see their own payslips only once the run is approved. Asking for someone else's payslip, or a draft, gets `404`, not `403`, so ids can't be probed.
- CSV cells that start with `=`, `+`, `-`, `@`, a tab or a carriage return get a leading `'`, so a name like `=HYPERLINK(…)` stays text when the register is opened in a spreadsheet.

**Consequences.** An employee who leaves in the first half of December gets no 13th-month line, since only the second December run computes it; the officer pays it outside the run. (Until ADR-011, mid-period joiners and leavers were left out of runs entirely.) A run prepared after the second December run has been approved, for an earlier period of the same year, is not included in that year's 13th-month pay. Payroll is normally run in order, so v1 accepts this.

## ADR-011: Pay joiners and leavers for the days they were employed, and settle a month's contributions in its last run

**Context.** v1 left anyone who joined or left during a period out of the run, for the officer to pay by hand. That is the most common case a real payroll has to handle, and the hand calculation is where mistakes happen. Two things need deciding: how much basic pay a part period earns, and how a month's contributions are split when the employee is not in both of its runs.

**Decision.**
- Basic pay for a part period is half the monthly salary times the share of the period's working days (days that are not the employee's rest days) they were employed: 6 of 11 working days earns 6/11 of the half. A share of the half, not the daily rate times the days, means a part period never pays more than a whole one, and a period whose missed days are all rest days is paid in full. The payslip line says how many days and why ("Basic pay for 6 of 11 working days (joined 2026-06-08)").
- Contributions are computed once for the month, on what the employee earns in it: their salary for a whole month, or the basic pay of the days they were employed for a part month. SSS and PhilHealth base contributions on actual earnings, and the tables' floors still apply.
- The month's last run that pays the employee takes the rest of the monthly amount. A leaver in the first half pays the whole month there; a joiner in the second half pays the whole month there; otherwise the second run takes the monthly amount less what the approved first-half payslip actually deducted, so the two always add up even when the base changed between runs (for example, an end date set after the first run was approved).
- Setting, moving or clearing an end date is refused (`409`) if it would change an approved period, using the same shared lock as timesheets and salaries (ADR-009). A timesheet day outside the employment is refused by the calculator as well as by the timesheet endpoint.

**Consequences.** Excluded employees are now only those with no salary on the period's first day. If the second-half run is prepared before the first-half run is approved, it assumes the first run took half; recomputing after the approval corrects it, and the inputs fingerprint (ADR-009) makes approval of a stale computation fail. A salary change in the middle of a period is still not prorated (requirements §8).

## ADR-012: Year-end tax adjustment in the employee's last run of the year

**Context.** The semi-monthly withholding table only approximates the year's income tax: its brackets are rounded, pay varies between runs, and the 13th-month pay above ₱90,000 is taxable only once, in December. The BIR requires the employer to compute the year's tax on the year's compensation (the annualization of RR 2-98 and RR 11-2018) and to withhold the difference in the last payroll of the year, or refund what was over-withheld, and to give each employee the year's figures on BIR Form 2316.

**Decision.**
- The adjustment is made in each employee's last run of the year with this employer: the second December run, or the run whose period holds their end date.
- That run's tax is the year's tax on all of the year's taxable pay (the approved payslips' taxable pay plus this run's), from the **annual graduated table** of the TRAIN law, less the tax those payslips withheld. The annual table is a rate table like the others (dated, versioned, recorded with each run), so a future change of the law is a new version, not new code.
- A positive difference is a normal `TAX` line. A negative one is a `TAX` line with a negative amount, described as a refund: it raises net pay, and it lowers that month's total of tax withheld, which is how the employer recovers it from its remittance. No line when the two are equal.
- The year's earlier payslips are read from approved runs only. The adjustment is refused (`409`) while an earlier run of the year is a draft, as the 13th-month pay is (ADR-010). They are part of the inputs fingerprint (ADR-009).
- The year-end tax summary (the figures of Form 2316: gross compensation, the non-taxable 13th-month pay, mandatory contributions, taxable compensation, tax due and tax withheld) is built from approved payslips, for an employee once the payslip with their adjustment is approved (`409` until then), and as a CSV of all employees once the second December run is approved.
- An end date can't be set on or before the last day of an approved period, nor moved or cleared from one (`409`), since that period's run would have needed the adjustment and the rest of the month's contributions (ADR-011).

**Consequences.** Only compensation from this employer is counted: income from a previous employer in the same year (their Form 2316) is out of scope, and so is the minimum wage earner's exemption. If the adjustment asks for more tax than the run's pay can cover, the payslip is left out of the run with the reason, for the officer to settle outside it. As with the 13th-month pay, a run prepared for an earlier period after the adjustment is approved is not included in it; payroll is normally run in order.

