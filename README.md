# Sahod: Philippine Payroll API

![CI](https://github.com/eksllbrs-xx/sahod-payroll-api/actions/workflows/ci.yml/badge.svg)
![.NET](https://img.shields.io/badge/.NET-10%20LTS-512BD4?logo=dotnet&logoColor=white)
![MySQL](https://img.shields.io/badge/MySQL-8.4-4479A1?logo=mysql&logoColor=white)
![License](https://img.shields.io/badge/license-MIT-green)

A payroll API for a small Philippine company, built with **ASP.NET Core 10** and **MySQL**. It turns salaries and timesheets into semi-monthly pay runs with SSS, PhilHealth, Pag-IBIG and withholding tax, has every run **approved by a second person**, and produces PDF payslips, a payroll register and the monthly remittance report. *Sahod* is Filipino for "wage".

> **Project status: ✅ complete (v1).** All planned features are done and tested. It runs locally with Docker Compose; it is not deployed to a public host. The statutory rates are seeded from published schedules. Check them against the official SSS, PhilHealth, Pag-IBIG and BIR issuances before using this for a real payroll.

![A payslip produced by the API](docs/images/payslip.png)

## Why this project

Small companies often run payroll in a spreadsheet: formulas copied from month to month, a contribution table updated in one sheet and not another, and no way to tell afterwards which rates a past payslip used. Payroll is also a classic place for fraud (one person preparing and paying their own run) and for quiet accidents (a recompute after payment that changes what was already paid).

Sahod treats those as engineering problems:

- **Every pay rule is explicit and unit-tested** in a pure calculator: no database, no clock. The tests use hand-worked payslips ([ADR-001](docs/decisions.md#adr-001-the-pay-rules-live-in-a-pure-calculator)).
- **Rates are dated data, not code.** A new SSS or BIR table is a new version with a start date, and old runs keep the versions they used ([ADR-003](docs/decisions.md#adr-003-statutory-rates-are-dated-immutable-data)).
- **An approved run can never change**: not through the API, not through a bug, not through a manual SQL statement. Database triggers refuse it, even for root ([ADR-004](docs/decisions.md#adr-004-approval-by-a-second-person-and-approved-runs-are-read-only-in-the-database)).
- **The approver approves exactly what they saw.** If a timesheet changes after the payslips were computed, approval is refused until the run is recomputed ([ADR-009](docs/decisions.md#adr-009-approve-only-what-was-computed-and-close-approved-periods-under-a-lock)).

## Features

**Pay rules** (details in [requirements §6](docs/requirements.md#6-pay-rules))
- Monthly-paid employees on semi-monthly periods (1st–15th, 16th–end of month); daily rate = monthly × 12 ÷ 261
- Premiums for overtime, rest days, special days and regular holidays (including holidays on rest days), and the night shift differential
- Unpaid absences, only on working days
- SSS (with the employer's EC premium), PhilHealth and Pag-IBIG, computed on the month's salary and split across its two runs, so they always add up to the monthly amount ([ADR-006](docs/decisions.md#adr-006-contributions-on-the-monthly-basic-salary-half-in-each-run))
- BIR withholding tax from the semi-monthly table (RR 11-2018)
- **Year-end tax adjustment** in each employee's last run of the year (the second December run, or the run in which they leave): the year's tax from the annual TRAIN table, less what was withheld, is withheld or refunded ([ADR-012](docs/decisions.md#adr-012-year-end-tax-adjustment-in-the-employees-last-run-of-the-year))
- **13th-month pay** in the second December run: 1/12 of the year's basic pay from approved payslips, tax-free up to ₱90,000 ([ADR-010](docs/decisions.md#adr-010-13th-month-pay-from-approved-payslips-and-reports-only-from-finished-data))
- `decimal` money, each payslip line rounded once; every line shows quantity × rate, so a payslip explains itself

**Workflow**
- Pay runs: **prepare → recompute → approve**, or discard a draft. One run per period.
- **Separation of duties**: a payroll officer prepares, an approver approves, and whoever last computed a run can't approve it. A database CHECK constraint enforces this too.
- Once a run is approved, the timesheets, salaries, holidays and rate tables that fed it are closed (`409`)
- Employees who join or leave mid-period are paid for the working days they were employed ([ADR-011](docs/decisions.md#adr-011-pay-joiners-and-leavers-for-the-days-they-were-employed-and-settle-a-months-contributions-in-its-last-run))
- Audit trail of every pay run action and salary change: who, what, when

**People and time**
- Employees with rest days, end dates and an **append-only salary history**
- Holiday calendar per year (regular and special days)
- Timesheets entered one by one or **imported from CSV**: all rows or none, every error listed with its line number

**Outputs**
- **PDF payslip** (QuestPDF); payslips from a draft run are marked "DRAFT - NOT APPROVED"
- **Payroll register** (CSV): one row per employee with every amount, plus totals
- **Monthly remittance report** (CSV): SSS, PhilHealth and Pag-IBIG shares per employee. It's refused until both runs of the month are approved.
- **Year-end tax summary** per employee, with the figures of BIR Form 2316 (JSON), and for all employees (CSV), once the year-end adjustment is approved
- CSV cells are protected against formula injection (`=HYPERLINK(…)` stays text in Excel)

**Security**
- JWT access tokens (60 min, no refresh tokens: [ADR-007](docs/decisions.md#adr-007-short-lived-access-tokens-only-no-refresh-tokens)); no self-registration, the first admin is seeded from configuration
- Lockout after 5 failed sign-ins, rate-limited sign-in, one generic error message for every sign-in failure
- Four roles: **Admin** (accounts and rate tables; sees no pay), **PayrollOfficer**, **Approver**, **Employee** (their own approved payslips only; anyone else's is `404`, so ids can't be probed)
- Secrets come from environment variables; passwords and salaries are kept out of the logs (checked by searching the logs of real runs)

## Tech stack

| Area | Choice |
|---|---|
| API | ASP.NET Core 10 (LTS) minimal APIs, C# |
| Data | EF Core 10, MySQL 8.4 (CHECK constraints, triggers, row locks) |
| PDF | QuestPDF (Community license) |
| API docs | OpenAPI 3.1 + Scalar |
| Logging, errors | Serilog, RFC 9457 ProblemDetails |
| Tests | xUnit v3, WebApplicationFactory, Testcontainers (real MySQL) |
| Delivery | Docker, Docker Compose, GitHub Actions |

## Architecture

```mermaid
flowchart LR
    C[Client<br/>Scalar docs, curl] -->|HTTP + Bearer JWT| API
    subgraph API[Sahod.Api · ASP.NET Core 10]
        E[Endpoints<br/>employees, timesheets, pay runs, reports]
        S[PayRunService<br/>loads inputs, saves payslips]
        PDF[Payslip PDF<br/>QuestPDF]
    end
    subgraph D[Sahod.Domain · no I/O]
        CALC[PayCalculator<br/>pure function]
        RT[Rate tables<br/>SSS, PhilHealth, Pag-IBIG, BIR]
    end
    E --> S --> CALC
    CALC --> RT
    S -->|EF Core| DB[(MySQL 8.4<br/>constraints + triggers)]
    E --> PDF
```

```mermaid
stateDiagram-v2
    [*] --> Draft: prepare (payroll officer)
    Draft --> Draft: recompute after corrections
    Draft --> Approved: approve (approver ≠ preparer, inputs unchanged)
    Draft --> [*]: discard
    Approved --> [*]
```

```
src/
  Sahod.Domain/       Pay calculator, rate tables, pay periods, employees, pay runs: no dependencies
  Sahod.Api/
    Features/         Auth, Users, Employees, Holidays, Timesheets, RateTables, PayRuns, Payslips, Reports
    Data/             DbContext, table configurations, migrations (with the triggers)
    Infrastructure/   Auth, audit, period locks, error handling
tests/
  Sahod.UnitTests/         the pay rules, against hand-worked payslips
  Sahod.IntegrationTests/  the API against real MySQL: workflow, roles, constraints, triggers, races
docs/                 requirements, architecture, design decisions (ADR-001 to ADR-010)
scripts/demo.sh       one pay period end to end with curl
```

More in [docs/architecture.md](docs/architecture.md), including the [data model and its constraints](docs/architecture.md#3-data-model).

## Getting started

**Prerequisites:** Docker with Compose. To run the tests or the API outside Docker, also the [.NET 10 SDK](https://dotnet.microsoft.com/download).

```bash
git clone https://github.com/eksllbrs-xx/sahod-payroll-api.git
cd sahod-payroll-api
cp .env.example .env        # then replace every change-me value
docker compose up -d --build
curl http://localhost:8080/health/ready   # "Healthy" once the database is migrated
```

The interactive API docs are at http://localhost:8080/scalar. Sign in with `POST /api/auth/login` using the seeded admin, then paste the `accessToken` into the docs' authentication box.

| Variable | Purpose |
|---|---|
| `MYSQL_ROOT_PASSWORD`, `MYSQL_PASSWORD` | Database passwords (required) |
| `MYSQL_DATABASE`, `MYSQL_USER` | Database and app user (default `sahod`) |
| `JWT_SIGNING_KEY` | At least 32 random characters, e.g. `openssl rand -base64 48` (required) |
| `SEED_ADMIN_EMAIL`, `SEED_ADMIN_PASSWORD` | The first administrator, created on startup if missing |
| `MYSQL_PORT`, `API_PORT` | Host ports (default 3306 and 8080) |

The migrations create database triggers, so Compose starts MySQL with `--log-bin-trust-function-creators=1`. Without it, MySQL refuses triggers from a user without SUPER while binary logging is on. CI starts the stack as that ordinary user, to catch exactly this.

## Try it: one pay period end to end

[`scripts/demo.sh`](scripts/demo.sh) runs a whole period against a freshly started stack with curl (it needs `python3` for reading JSON). These are the steps:
1. Create staff accounts and an employee earning ₱26,100 a month.
2. Import timesheets with overtime, night work, a rest day, Independence Day and an absence.
3. Prepare the run as the officer, then approve it as the approver.
4. Show that the closed period can't be changed.
5. Download the employee's own payslip.

This is its real output:

```
$ ./scripts/demo.sh
...
4. The officer prepares the pay run for 1-15 June
   status: Draft | totals: {'payslips': 1, 'gross': 15420.0, 'deductions': 1665.26, 'net': 13754.74, 'employerContributions': 1741.25}
5. The officer may not approve it; the approver does
   officer: HTTP 403
   approver: Approved
6. The approved period is closed: correcting a timesheet now gets 409
   409 The pay run for 2026-06-01 to 2026-06-15 is approved; its timesheets, salaries and holidays can't change.
7. The employee downloads their own payslip; the officer downloads the register
   Basic pay (half of the monthly salary)                             13,050.00
   Unpaid absences                                                    -1,200.00
   Overtime on an ordinary working day (125%)                            375.00
   Night differential on an ordinary working day (10% of 100%)            45.00
   Work on a rest day (130%)                                           1,560.00
   Premium for work on a regular holiday (+100%)                       1,200.00
   Overtime on a regular holiday (260%)                                  390.00
   SSS contribution                                                      650.00
   PhilHealth contribution                                               326.25
   Pag-IBIG contribution                                                 100.00
   Withholding tax                                                       589.01
   Net pay                                                            13,754.74
```

The hourly rate is 26,100 × 12 ÷ 261 ÷ 8 = ₱150. The withholding tax is 15% × (taxable 14,343.75 − 10,417) = ₱589.01.

## API

| Method | Path | Who |
|---|---|---|
| POST | `/api/auth/login`, GET `/api/auth/me` | anyone / signed-in users |
| GET, POST | `/api/users` | admin |
| GET, POST, PUT | `/api/employees`, `/api/employees/{id}`; POST `/api/employees/{id}/salaries` | payroll staff read, officer writes |
| GET, PUT | `/api/holidays/{year}` | payroll staff read, officer writes |
| GET, PUT, DELETE | `/api/timesheets…`; POST `/api/timesheets/import` (CSV) | payroll staff read, officer writes |
| GET, POST | `/api/rate-tables` | admin and payroll staff read, admin adds versions |
| POST | `/api/pay-runs`, `/api/pay-runs/{id}/recompute`; DELETE `/api/pay-runs/{id}` | officer |
| POST | `/api/pay-runs/{id}/approve` | approver, not the preparer |
| GET | `/api/pay-runs…`, `/api/pay-runs/{id}/register.csv`, `/api/reports/remittances/{year}/{month}.csv` | payroll staff |
| GET | `/api/payslips/{id}`, `/api/payslips/{id}.pdf` | payroll staff, or the employee once approved |
| GET | `/api/employees/{id}/tax-summary/{year}`, `/api/reports/annual-tax/{year}.csv` | payroll staff |
| GET | `/api/me/payslips`, `/api/me/tax-summary/{year}` | employee |

The full table with status codes is in [architecture §5](docs/architecture.md#5-api-outline). Errors are RFC 9457 ProblemDetails.

![The interactive API docs](docs/images/api-docs.png)

## Testing

```bash
dotnet test     # needs Docker: the integration tests start their own MySQL with Testcontainers
```

**215 tests: 134 unit and 81 integration**, all passing in repeated local runs and in a clean Release build. CI runs them on every push and pull request, then starts the Docker Compose stack.

- **Unit tests (the pay rules):** hand-worked payslips for every day type, each contribution bracket edge, tax brackets, rounding, 13th-month pay above and below the ₱90,000 exemption, prorating, and the year-end tax adjustment (withholding, refund, none).
- **Integration tests (the real API on real MySQL):** roles and access, the CSV import, the whole pay run workflow, closed periods, the reports and the PDF. They also bypass the API with raw SQL to prove that the CHECK constraints and **triggers** refuse changes to an approved run.
- **Race tests:** simultaneous approvals succeed exactly once. Simultaneous prepares create one run. An approval racing a recompute never freezes a half-replaced run. A timesheet edit racing an approval either lands first or gets `409`, never both. That last test staggers the requests so that each side wins some rounds, and it fails unless both outcomes occur.
- **Mutation checks:** I removed each safeguard on purpose (separation of duties, the inputs check, the closed-period checks and their `FOR SHARE` lock, the triggers, the formula guard, the remittance check and others). Each time, a test failed.

These tests found real bugs during development:
- **A deadlock:** simultaneous prepares deadlocked in MySQL ([ADR-009](docs/decisions.md#adr-009-approve-only-what-was-computed-and-close-approved-periods-under-a-lock)).
- **A date bug:** the MySQL provider couldn't read back `DateOnly` values ([ADR-008](docs/decisions.md#adr-008-store-dateonly-through-a-value-converter)).
- **A startup failure:** the app couldn't create its triggers as an ordinary user. This one only showed up when running the real Compose stack, which is why CI now runs it.

## Design decisions

Ten short ADRs in [docs/decisions.md](docs/decisions.md), among them:

- **ADR-001:** a pure calculator.
- **ADR-003:** dated, immutable rate tables.
- **ADR-004:** second-person approval and triggers.
- **ADR-005:** row locks on the pay run.
- **ADR-009:** an inputs fingerprint and closed periods under a shared lock.
- **ADR-010:** 13th-month pay and reports only from finished data.
- **ADR-011:** joiners and leavers paid for the working days they were employed, and a month's contributions that add up.
- **ADR-012:** the year-end tax adjustment in each employee's last run of the year.

## Limitations and future work

Out of scope for v1 (full list in [requirements §8](docs/requirements.md#8-out-of-scope-v1)):
- Daily-paid employees.
- Prorating for a salary change in the middle of a period.
- Lateness and undertime.
- BIR forms and filing (2316 as a form, 1601-C, alphalist), and income from a previous employer in the year-end adjustment.
- Loans and leave.
- Bank payment files.
- A user interface.

One simplification: the night differential uses the day's first-eight-hours rate even for night overtime, which slightly underpays those hours.

The natural next steps would be:
- Prorating a salary change in the middle of a period.
- Printing BIR Form 2316 from the year-end tax summary.
- A small web front end for the officer and the approver.

## License and author

MIT, see [LICENSE](LICENSE). Built by **Erika Llabres** ([@eksllbrs-xx](https://github.com/eksllbrs-xx)) as part of a backend portfolio.
