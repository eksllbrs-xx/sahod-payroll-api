# Sahod: architecture

## 1. System overview

```mermaid
flowchart LR
    C[Client<br/>Scalar docs, curl, a future UI] -->|HTTPS + Bearer JWT| API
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
    S -->|EF Core| DB[(MySQL 8.4)]
    E --> PDF
```

- **The calculator knows nothing about the database.** `PayCalculator.Compute(inputs) → payslip` takes an employee's salary, the period's days with their type and hours, and the rate tables, and returns payslip lines. All pay rules live there, and nearly all tests of the rules are plain unit tests with hand-computed expectations.
- **The API does the I/O around it**: loads inputs for a period, calls the calculator per employee, saves payslips in one transaction, and enforces the workflow (who may prepare, recompute and approve).
- One process, one database. A payroll for a small company is a few hundred payslips a month; nothing here needs a queue or a cache.

## 2. Pay run lifecycle

```mermaid
stateDiagram-v2
    [*] --> Draft: prepare (payroll officer)
    Draft --> Draft: recompute after timesheet corrections
    Draft --> Approved: approve (approver ≠ preparer)
    Draft --> [*]: discard
    Approved --> [*]
```

- **Draft**: payslips exist and can be read, recomputed or discarded. Recomputing replaces all payslips of the run.
- **Approved**: final. Payslips, their lines and the rate versions they used never change. Timesheets and salaries dated inside the period are locked too. A mistake found later is corrected with an adjustment line in a later run (v1: entered as a timesheet or one-off adjustment in the next period).
- Approving and recomputing take a lock on the pay-run row first, so two simultaneous actions on one run queue up: one succeeds, the other sees the new state and gets `409` (ADR-005).
- A run stores a fingerprint of its inputs. Approval recomputes the fingerprint and refuses (`409`) if a timesheet, salary, holiday or rate changed since the payslips were computed: the approver always approves what they saw (ADR-009).
- Employees who join or leave during the period are paid basic pay for the working days they were employed, and the month's contributions are settled in their last run of the month (ADR-011). Only an employee with no salary on the period's first day is left out, listed in the run's `exclusions` for the officer to pay outside it.

## 3. Data model

```mermaid
erDiagram
    USERS ||--o| EMPLOYEES : "may be"
    EMPLOYEES ||--|{ SALARIES : "has history"
    EMPLOYEES ||--o{ TIMESHEET_ENTRIES : logs
    EMPLOYEES ||--o{ PAYSLIPS : receives
    PAY_RUNS ||--|{ PAYSLIPS : contains
    PAYSLIPS ||--|{ PAYSLIP_LINES : "itemized as"
    PAY_RUNS }o--|{ RATE_TABLES : "computed with"

    USERS { char36 Id PK; varchar Email UK; varchar PasswordHash; varchar Role }
    EMPLOYEES { char36 Id PK; varchar EmployeeNo UK; char36 UserId FK "nullable, UK"; varchar FullName; date HiredOn; date EndedOn; int RestDayMask }
    SALARIES { bigint Id PK; char36 EmployeeId FK; date EffectiveFrom "1st or 16th"; decimal12_2 MonthlyBasic; char36 CreatedBy FK }
    HOLIDAYS { date Date PK; varchar Kind; varchar Name }
    TIMESHEET_ENTRIES { bigint Id PK; char36 EmployeeId FK; date WorkDate; decimal4_2 RegularHours; decimal4_2 OvertimeHours; decimal4_2 NightHours; bool Absent }
    RATE_TABLES { int Id PK; varchar Kind; date EffectiveFrom; json Brackets }
    PAY_RUNS { char36 Id PK; date PeriodStart UK; date PeriodEnd; varchar Status; char36 PreparedBy; char36 ApprovedBy; datetime6 ApprovedUtc; int Version }
    PAYSLIPS { char36 Id PK; char36 PayRunId FK; char36 EmployeeId FK; decimal12_2 Gross; decimal12_2 Deductions; decimal12_2 Net }
    PAYSLIP_LINES { bigint Id PK; char36 PayslipId FK; varchar Code; varchar Description; decimal Quantity; decimal Rate; decimal12_2 Amount; bool EmployerShare }
    AUDIT_ENTRIES { bigint Id PK; varchar Entity; varchar EntityId; varchar Action; char36 ActorId; datetime6 AtUtc; json Details }
```

### Key constraints

| Table | Constraint | Rule it enforces |
|---|---|---|
| `salaries` | UNIQUE (EmployeeId, EffectiveFrom); CHECK MonthlyBasic > 0 | One salary per employee per date; history is append-only (no update endpoint) |
| `timesheet_entries` | UNIQUE (EmployeeId, WorkDate); CHECK hours between 0 and 24, Overtime ≥ 0, Night ≤ Regular + Overtime | One entry per person per day |
| `rate_tables` | UNIQUE (Kind, EffectiveFrom) | One version of a table per start date; rows are never updated (ADR-003) |
| `pay_runs` | UNIQUE (PeriodStart); CHECK Status IN ('Draft','Approved'); CHECK ApprovedBy <> PreparedBy | One run per period; separation of duties, also in the database |
| `pay_run_rate_tables` | PK (PayRunId, RateTableId) | Records exactly which table versions a run used |
| `payslips` | UNIQUE (PayRunId, EmployeeId) | One payslip per employee per run |
| `payslips` | CHECK Net = Gross − Deductions AND Net ≥ 0 | A stored payslip always adds up |
| Triggers | `BEFORE UPDATE/DELETE` on an approved `pay_runs` row; `BEFORE INSERT/UPDATE/DELETE` on `payslips`, `payslip_lines` and `pay_run_rate_tables` of an approved run; `BEFORE UPDATE/DELETE` on `rate_tables` | An approved run and the rates it used cannot be changed, even by a bug or a manual SQL statement (ADR-003, ADR-004) |

Money columns are `DECIMAL(12,2)`; rates inside the JSON brackets are decimals in the domain model and validated when a table version is added.

## 4. Computing one payslip

```mermaid
flowchart TB
    A[Salary in effect on PeriodStart] --> R[Daily = monthly × 12 ÷ 261<br/>Hourly = daily ÷ 8]
    H[Holidays + rest days] --> T[Day type for each date]
    TS[Timesheet entries] --> T
    R & T --> P[Basic pay ÷ 2, absences,<br/>premiums by day type, night differential]
    P --> G[Gross pay]
    M[Salary in effect on the month's first day] --> K[SSS, PhilHealth, Pag-IBIG<br/>on monthly basic, half per run]
    G & K --> W[Taxable = gross − exempt 13th month − employee shares<br/>BIR semi-monthly table, or in the last run of the year:<br/>annual table on the year's taxable pay − tax withheld]
    W --> N[Net = gross − employee shares − tax]
```

Every box produces payslip lines; the totals are sums of already-rounded lines (ADR-002).

## 5. API outline

| Method | Path | Who |
|---|---|---|
| POST | `/api/auth/login` | anyone (rate-limited, lockout after 5 failures) |
| GET | `/api/auth/me` | any signed-in user |
| GET/POST | `/api/users` | admin; an Employee account is linked to one employee |
| GET | `/api/employees`, `/api/employees/{id}` | payroll staff (officer, approver) |
| POST/PUT | `/api/employees`, `/api/employees/{id}` | payroll officer |
| POST | `/api/employees/{id}/salaries` | payroll officer |
| GET | `/api/holidays/{year}` | payroll staff |
| PUT | `/api/holidays/{year}` (replaces the year) | payroll officer |
| GET | `/api/timesheets?from&to&employeeId` | payroll staff |
| PUT/DELETE | `/api/timesheets/{employeeId}/{date}` | payroll officer |
| POST | `/api/timesheets/import` (CSV body, all rows or none) | payroll officer |
| POST | `/api/pay-runs` `{ periodStart }` | payroll officer: prepare a draft |
| POST | `/api/pay-runs/{id}/recompute` | payroll officer |
| POST | `/api/pay-runs/{id}/approve` | approver, not the preparer; `409` if the inputs changed since computing |
| DELETE | `/api/pay-runs/{id}` | payroll officer: discard a draft |
| GET | `/api/pay-runs`, `/api/pay-runs/{id}`, `/api/pay-runs/{id}/payslips` | payroll staff |
| GET | `/api/pay-runs/{id}/register.csv` | payroll staff; one row per payslip and a totals row |
| GET | `/api/reports/remittances/{year}/{month}.csv` | payroll staff; `409` until both runs of the month are approved |
| GET | `/api/employees/{id}/tax-summary/{year}`; `/api/me/tax-summary/{year}` | payroll staff; the employee for their own. `404` without approved payslips that year, `409` until the year-end adjustment is approved |
| GET | `/api/reports/annual-tax/{year}.csv` | payroll staff; `409` until the year's second December run is approved |
| GET | `/api/payslips/{id}`, `/api/payslips/{id}.pdf` | payroll staff, or the employee it belongs to once the run is approved (anyone else: `404`) |
| GET | `/api/me/payslips` | employee: their approved payslips |
| GET | `/api/rate-tables` | admin and payroll staff |
| POST | `/api/rate-tables` (a new version; `409` if it would start inside an approved period) | admin |

The timesheet import takes a `text/csv` body of at most 1 MB and 5,000 rows:

```
employee_no,date,regular_hours,overtime_hours,night_hours,absent
E-0001,2026-06-01,8,2,0,
E-0002,2026-06-01,0,0,0,yes
```

If any row is wrong, nothing is saved and the `400` response lists every error with its line number in `rowErrors`.

Errors are RFC 9457 ProblemDetails: `400` for rule violations, `403` for the wrong role or the preparer approving, `404` for another employee's payslip (no hint that it exists), `409` for a run that is no longer a draft or a period that already has one.

## 6. Folder structure

```
sahod-payroll-api/
  src/
    Sahod.Domain/            # no dependencies
      Pay/                   # PayCalculator, PayInput, PayslipLine, PremiumRates
      Rates/                 # SssTable, PhilHealthTable, PagIbigTable, WithholdingTable (+ validation)
      Calendar/              # PayPeriod, WorkCalendar (rest days, holidays), Holiday
      Employees/ Users/ Timesheets/ PayRuns/   # entities and their rules
    Sahod.Api/
      Features/              # Auth, Users, Employees, Holidays, Timesheets, RateTables, PayRuns, Payslips (+ PDF), Reports
      Data/                  # DbContext, configurations, migrations (with the triggers), seeding
      Infrastructure/        # auth, period locks, ProblemDetails, audit
  tests/
    Sahod.UnitTests/         # calculator and rate tables: hand-computed payslips
    Sahod.IntegrationTests/  # API + real MySQL: workflow, constraints, roles, races
  docs/                      # requirements, architecture, decisions
  scripts/demo.sh            # one pay period end to end with curl
  Dockerfile  compose.yaml  .env.example  .github/workflows/ci.yml
```

## 7. Development plan

| Step | Milestone | Done when | Example commits |
|---|---|---|---|
| 1 | **Skeleton and calculator** | Solution, health checks, Docker Compose, CI; `PayCalculator` and the four rate tables with unit tests for every day type, bracket edges and rounding | `feat(domain): premiums by day type` · `feat(rates): SSS contribution brackets` |
| 2 | **People and time** | Auth with roles, employees, salary history, holidays, timesheets with CSV import; integration tests | `feat(timesheets): import a CSV, all rows or none` |
| 3 | **Pay runs** | Prepare, recompute, discard, approve with separation of duties; rate versions recorded; approved runs protected by triggers; race tests | `feat(pay-runs): approval by a second person locks the run` |
| 4 | **Outputs** | Payslip JSON and PDF, payroll register, remittance report, employee self-service, 13th-month pay | `feat(payslips): PDF payslip` |
| 5 | **Docs and review** | README with real output, screenshots of a real PDF payslip, review | `docs: write README` |
