using System.Globalization;
using Sahod.Domain.Pay;

namespace Sahod.Api.Features.Timesheets;

public sealed record RowError(int Line, string Message);

internal sealed record CsvRow(int Line, string EmployeeNo, WorkDay Day);

/// <summary>
/// Reads the timesheet import format. Values never contain commas, so no quoting is needed:
/// <code>
/// employee_no,date,regular_hours,overtime_hours,night_hours,absent
/// E-0001,2026-06-01,8,2,0,
/// E-0002,2026-06-01,0,0,0,yes
/// </code>
/// Empty hours mean 0; absent is yes/no, true/false, 1/0 or empty (no).
/// </summary>
internal static class TimesheetCsv
{
    public const string Header = "employee_no,date,regular_hours,overtime_hours,night_hours,absent";
    public const int MaxRows = 5_000;

    public static (List<CsvRow> Rows, List<RowError> Errors) Parse(TextReader reader)
    {
        var rows = new List<CsvRow>();
        var errors = new List<RowError>();

        var header = reader.ReadLine();
        if (!string.Equals(header?.Trim(), Header, StringComparison.OrdinalIgnoreCase))
        {
            errors.Add(new RowError(1, $"The first line must be the header: {Header}"));
            return (rows, errors);
        }

        var line = 1;
        while (reader.ReadLine() is { } text)
        {
            line++;
            if (string.IsNullOrWhiteSpace(text))
            {
                continue;
            }

            if (rows.Count + errors.Count >= MaxRows)
            {
                errors.Add(new RowError(line, $"A file can have at most {MaxRows} rows; split it into several imports."));
                break;
            }

            var fields = text.Split(',').Select(f => f.Trim()).ToArray();
            if (fields.Length != 6)
            {
                errors.Add(new RowError(line, $"Expected 6 values separated by commas, found {fields.Length}."));
                continue;
            }

            var problems = new List<string>();
            if (fields[0].Length == 0)
            {
                problems.Add("employee_no is empty");
            }

            if (!DateOnly.TryParseExact(fields[1], "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var date))
            {
                problems.Add($"date '{fields[1]}' is not a date like 2026-06-01");
            }

            var regular = Hours(fields[2], "regular_hours", problems);
            var overtime = Hours(fields[3], "overtime_hours", problems);
            var night = Hours(fields[4], "night_hours", problems);
            bool? absent = fields[5].ToUpperInvariant() switch
            {
                "" or "NO" or "FALSE" or "0" => false,
                "YES" or "TRUE" or "1" => true,
                _ => null,
            };
            if (absent is null)
            {
                problems.Add($"absent '{fields[5]}' should be yes, no or empty");
            }

            if (problems.Count > 0)
            {
                errors.Add(new RowError(line, string.Join("; ", problems) + "."));
                continue;
            }

            rows.Add(new CsvRow(line, fields[0].ToUpperInvariant(), new WorkDay(date, regular, overtime, night, absent!.Value)));
        }

        if (rows.Count == 0 && errors.Count == 0)
        {
            errors.Add(new RowError(line, "The file has no rows after the header."));
        }

        return (rows, errors);
    }

    private static decimal Hours(string value, string name, List<string> problems)
    {
        if (value.Length == 0)
        {
            return 0;
        }

        if (decimal.TryParse(value, NumberStyles.AllowDecimalPoint | NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var hours))
        {
            return hours;
        }

        problems.Add($"{name} '{value}' is not a number");
        return 0;
    }
}
