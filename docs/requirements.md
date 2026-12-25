# Sahod: requirements

*Sahod* is Filipino for "wage". Sahod is a payroll API for a small Philippine company: it turns salaries and timesheets into semi-monthly pay runs with the statutory deductions, has them approved by a second person, and produces payslips and remittance reports.

## 1. Problem

Small companies often run payroll in a spreadsheet. The formulas are copied from month to month, a contribution table is updated in one sheet and not another, and nobody can say afterwards which rates a past payslip used. Mistakes cost money twice: an employee is underpaid or overpaid, and a wrong SSS, PhilHealth or Pag-IBIG remittance has to be corrected with the agency.

## 2. Objectives

- Compute pay from **explicit, tested rules**: the premium for each kind of day, each contribution, the withholding tax.
- Keep **statutory rates as dated data**, not code, so a new SSS or BIR table is a new row with a start date, and old pay runs keep the rates they were computed with.
- Make a pay run **reviewable and final**: one person prepares it, a different person approves it, and an approved run never changes.
- Show the backend skills an international employer screens for: domain modelling, money handling, database design, concurrency, authorization, testing against a real database, Docker and CI.

## 3. Users

| User | Needs |
|---|---|
| Payroll officer | Maintains employees, salaries, holidays and timesheets; prepares pay runs and checks them |
| Approver (finance) | Reviews a prepared run and approves it; cannot approve a run they prepared |
| Employee | Reads and downloads their own payslips, nothing else |
| Administrator | Manages user accounts and roles, and the statutory rate tables |

## 4. Functional requirements

### Employees and pay data
- FR-1 **Employees**: employee number, name, email, hire date, optional end date, tax status (all employees under the TRAIN-law table; no exemptions by dependants), and their weekly rest days (default Saturday and Sunday).
- FR-2 **Salary history**: monthly basic salary with an effective date. The salary in effect on the first day of a pay period applies to the whole period. History is append-only.
- FR-3 **Holiday calendar**: dates marked as *regular holiday* or *special non-working day*, maintained per year.
- FR-4 **Timesheets**: one entry per employee per date with regular hours worked, overtime hours, night hours (10 pm–6 am) and an *absent* flag (unpaid). Entries can be added one by one or imported from CSV, with row-level errors reported and nothing saved if any row is invalid.

### Pay computation (rules in §6)
- FR-5 **Pay runs** for semi-monthly periods (1st–15th, 16th–end of month). One run per period.
- FR-6 For each active employee the run computes: basic pay for the period, deductions for absences, premiums for overtime, rest-day, holiday and night work, the employee's SSS, PhilHealth and Pag-IBIG shares, withholding tax, and net pay. The employer's shares are computed too, for the remittance report.
- FR-7 **13th-month pay**: in the second December run, 1/12 of the basic salary earned in the calendar year, tax-free up to ₱90,000.
- FR-8 Every amount on a payslip is a **line** with a code, a description and, where it applies, quantity × rate, so a payslip explains itself.

### Workflow
- FR-9 A run is **Draft** while it is prepared: it can be recomputed after timesheet corrections.
- FR-10 **Approval** by a user with the approver role who did not prepare the run. Approval locks the run: its payslips, and the rate tables they used, never change again. A later correction is an adjustment line in a later run.
- FR-11 Timesheets and salaries inside an approved period can no longer be changed.
- FR-12 **Audit trail** of every pay-run action and every salary change: who, what, when.

### Outputs
- FR-13 **Payslip** per employee and run, as JSON and as a PDF.
- FR-14 **Payroll register** (CSV): one row per employee with every amount, and totals.
- FR-15 **Monthly remittance report** (CSV): per employee, the SSS, PhilHealth and Pag-IBIG employee and employer shares for a month, across its two runs.
- FR-16 Employees see **only their own** payslips; everything else is staff-only.

### Statutory rate tables
- FR-17 Rate tables for SSS, PhilHealth, Pag-IBIG and the BIR withholding table, each with an effective date. A run uses, for each table, the version in effect on the period's last day, and records which version it used.
- FR-18 A table version is validated when it is added (brackets ordered, no gaps, rates between 0 and 1) and can never be edited afterwards.

## 5. Non-functional requirements

| ID | Area | Requirement |
|---|---|---|
| NFR-1 | Correctness | The pay calculator is a pure function, unit-tested against hand-computed payslips for every day type and contribution bracket edge |
| NFR-2 | Money | `decimal` everywhere; each line rounded to centavos (half away from zero) once, at the line; totals are sums of rounded lines, so a payslip always adds up |
| NFR-3 | Integrity | Database constraints back the rules: one run per period, one timesheet entry per employee per day, one payslip per employee per run; approved runs are protected in code and by a database trigger |
| NFR-4 | Concurrency | Two people approving or recomputing the same run at once: exactly one wins, the other gets `409`, never a `500` |
| NFR-5 | Security | JWT with roles; separation of duties for approval; rate-limited sign-in; employees see only their own data; no salary data in logs |
| NFR-6 | Testing | Unit tests for the calculator; integration tests against real MySQL (Testcontainers) for the API, workflow, constraints and races |
| NFR-7 | Delivery | One `docker compose up` runs MySQL and the API, seeded with the rate tables; CI runs every test and builds the image |
| NFR-8 | Cost | Free tools only. QuestPDF under its Community license (free for individuals and for OSI-licensed open-source projects) |

## 6. Pay rules

These follow the DOLE *Handbook on Workers' Statutory Monetary Benefits* and the agencies' published tables. Where the law leaves a choice to the employer, the choice made here is stated.

**Rates of pay.** Employees are monthly-paid. Daily rate = monthly salary × 12 ÷ 261 (the factor for a five-day week: the monthly salary covers every weekday, regular holidays included). Hourly rate = daily rate ÷ 8. Basic pay for a semi-monthly period = monthly salary ÷ 2.

**Absences.** An unpaid absence on a working day (not a rest day or a holiday) deducts one daily rate. The calculator refuses an absence recorded on any other day.

**Work on a day the salary does not cover, or premium on one it does.** Hours are paid at the hourly rate × the multiplier below. On days the monthly salary already covers (ordinary weekdays and holidays falling on weekdays), only the part above 100% is added.

| Day | First 8 hours | Overtime hours |
|---|---|---|
| Ordinary working day | covered by salary | 125% |
| Rest day | 130% | 169% |
| Special non-working day | 130% | 169% |
| Special non-working day on a rest day | 150% | 195% |
| Regular holiday | 200% | 260% |
| Regular holiday on a rest day | 260% | 338% |

**Night shift differential.** 10% of the hourly rate for that day type, for each hour between 10 pm and 6 am. Simplification: timesheets record night hours per day, not whether they were regular or overtime hours, so the differential is always based on the day's first-eight-hours rate. The law bases it on the overtime rate for night hours that are also overtime, so this slightly underpays those hours.

**Contributions** are computed on the monthly basic salary in effect on the first day of the month and deducted half in each of the month's two runs (ADR-006):
- **SSS**: 15% of the monthly salary credit (MSC), employer 10%, employee 5%; the MSC is ₱5,000 to ₱35,000 in ₱500 steps. The employer also pays the Employees' Compensation premium (₱10, or ₱30 from an MSC of ₱15,000).
- **PhilHealth**: 5% of the monthly basic salary, floor ₱10,000, ceiling ₱100,000, shared equally.
- **Pag-IBIG**: employee 2% (1% at a monthly salary of ₱1,500 or less), employer 2%, on a monthly fund salary capped at ₱10,000.

**Withholding tax.** BIR semi-monthly table (RR 11-2018 Annex E, in force from 1 January 2023) on the period's taxable pay: gross pay minus the 13th-month pay up to its exemption, minus the employee's contributions for the period. Year-end annualization (the December true-up) is out of scope for v1.

**Seeded values.** The tables above are seeded as the versions in effect from January 2025 (SSS, PhilHealth) and February 2024 (Pag-IBIG), and January 2023 (BIR). They were taken from the agencies' published schedules as summarized by several independent sources; check them against the official SSS, PhilHealth, HDMF and BIR issuances before using this for a real payroll.

## 7. Tech stack

| Area | Choice | Why |
|---|---|---|
| API | ASP.NET Core 10 minimal APIs | C# is my main language; .NET 10 is the current LTS |
| Data | EF Core 10, MySQL 8.4 | The relational constraints carry part of the rules; same stack as my other .NET projects |
| PDF | QuestPDF (Community license) | Code-first layout, no browser or HTML-to-PDF dependency |
| Docs | OpenAPI + Scalar | Interactive API docs |
| Logging & errors | Serilog, RFC 9457 ProblemDetails | |
| Testing | xUnit v3, WebApplicationFactory, Testcontainers | Real MySQL in tests, so constraints and locks are exercised |
| Delivery | Docker, Docker Compose, GitHub Actions | |

## 8. Out of scope (v1)

Daily-paid employees, salary changes in the middle of a period (prorating), deductions for lateness and undertime, the rule that an absence on the day before a regular holiday makes the holiday unpaid, the tax exemption of minimum wage earners, income from a previous employer in the year-end tax adjustment, BIR forms and filing (2316 as a printable form, 1601-C, alphalist), loans and other voluntary deductions, leave balances, bank payment files, several companies in one installation, deployment to a public host, and a user interface (the API has interactive docs).
