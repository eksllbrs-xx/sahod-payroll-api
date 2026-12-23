#!/usr/bin/env bash
# Walks through one pay period against a freshly started stack (docker compose up -d):
# staff accounts, an employee, holidays, a timesheet import, a pay run prepared by the officer and
# approved by a second person, the employee's own PDF payslip, and the register.
#
# Needs curl and python3. Reads SEED_ADMIN_EMAIL, SEED_ADMIN_PASSWORD and API_PORT from .env.
# The demo accounts use the password below; they are for a local stack only.
set -euo pipefail
cd "$(dirname "$0")/.."
set -a; . ./.env; set +a
BASE="http://localhost:${API_PORT:-8080}"
DEMO_PASSWORD="demo-password-123"
OUT="${1:-demo-output}"
mkdir -p "$OUT"

json() { python3 -c "import sys,json; d=json.load(sys.stdin); print($1)"; }
post() { curl -sf "$BASE$1" -H "Content-Type: application/json" -H "Authorization: Bearer $2" -d "$3"; }
token() { curl -sf "$BASE/api/auth/login" -H "Content-Type: application/json" -d "{\"email\":\"$1\",\"password\":\"$2\"}" | json "d['accessToken']"; }

echo "1. The administrator creates a payroll officer and an approver"
ADMIN=$(token "$SEED_ADMIN_EMAIL" "$SEED_ADMIN_PASSWORD")
post /api/users "$ADMIN" "{\"email\":\"officer@sahod.local\",\"fullName\":\"Ana Reyes\",\"role\":\"PayrollOfficer\",\"password\":\"$DEMO_PASSWORD\"}" >/dev/null
post /api/users "$ADMIN" "{\"email\":\"approver@sahod.local\",\"fullName\":\"Ben Santos\",\"role\":\"Approver\",\"password\":\"$DEMO_PASSWORD\"}" >/dev/null
OFFICER=$(token officer@sahod.local "$DEMO_PASSWORD")
APPROVER=$(token approver@sahod.local "$DEMO_PASSWORD")

echo "2. The officer adds an employee earning 26,100 a month, and June's holiday"
EMPLOYEE=$(post /api/employees "$OFFICER" '{"employeeNo":"E-0001","fullName":"Juan dela Cruz","hiredOn":"2026-01-05","monthlyBasic":26100}' | json "d['id']")
curl -sf -X PUT "$BASE/api/holidays/2026" -H "Content-Type: application/json" -H "Authorization: Bearer $OFFICER" \
  -d '[{"date":"2026-06-12","kind":"Regular","name":"Independence Day"}]' >/dev/null
post /api/users "$ADMIN" "{\"email\":\"juan@sahod.local\",\"fullName\":\"Juan dela Cruz\",\"role\":\"Employee\",\"password\":\"$DEMO_PASSWORD\",\"employeeId\":\"$EMPLOYEE\"}" >/dev/null

echo "3. The officer imports timesheets: overtime, night work, a rest day, the holiday and an absence"
printf 'employee_no,date,regular_hours,overtime_hours,night_hours,absent\nE-0001,2026-06-02,8,2,3,\nE-0001,2026-06-06,8,0,0,\nE-0001,2026-06-10,0,0,0,yes\nE-0001,2026-06-12,8,1,0,\n' \
  | curl -sf "$BASE/api/timesheets/import" -H "Content-Type: text/csv" -H "Authorization: Bearer $OFFICER" --data-binary @- ; echo

echo "4. The officer prepares the pay run for 1-15 June"
RUN=$(post /api/pay-runs "$OFFICER" '{"periodStart":"2026-06-01"}')
echo "$RUN" | json "'   status:', d['status'], '| totals:', d['totals']"
RUN_ID=$(echo "$RUN" | json "d['id']")

echo "5. The officer may not approve it; the approver does"
echo "   officer: HTTP $(curl -s -o /dev/null -w '%{http_code}' -X POST "$BASE/api/pay-runs/$RUN_ID/approve" -H "Authorization: Bearer $OFFICER")"
curl -sf -X POST "$BASE/api/pay-runs/$RUN_ID/approve" -H "Authorization: Bearer $APPROVER" | json "'   approver:', d['status']"

echo "6. The approved period is closed: correcting a timesheet now gets 409"
curl -s -X PUT "$BASE/api/timesheets/$EMPLOYEE/2026-06-02" -H "Content-Type: application/json" -H "Authorization: Bearer $OFFICER" \
  -d '{"regularHours":8}' | json "'  ', d['status'], d['detail']"

echo "7. The employee downloads their own payslip; the officer downloads the register"
JUAN=$(token juan@sahod.local "$DEMO_PASSWORD")
PAYSLIP=$(curl -sf "$BASE/api/me/payslips" -H "Authorization: Bearer $JUAN" | json "d[0]['id']")
curl -sf "$BASE/api/payslips/$PAYSLIP" -H "Authorization: Bearer $JUAN" > "$OUT/payslip.json"
curl -sf "$BASE/api/payslips/$PAYSLIP.pdf" -H "Authorization: Bearer $JUAN" -o "$OUT/payslip.pdf"
curl -sf "$BASE/api/pay-runs/$RUN_ID/register.csv" -H "Authorization: Bearer $OFFICER" -o "$OUT/register.csv"
python3 - "$OUT/payslip.json" <<'PY'
import json, sys
p = json.load(open(sys.argv[1]))
for line in p["lines"]:
    if line["kind"] != "EmployerContribution":
        print(f"   {line['description'][:64]:<64} {line['amount']:>11,.2f}")
print(f"   {'Net pay':<64} {p['net']:>11,.2f}")
PY
echo "   Saved $OUT/payslip.pdf, $OUT/payslip.json and $OUT/register.csv"
