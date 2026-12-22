namespace Sahod.Api.Data.Migrations;

/// <summary>
/// The triggers that keep approved pay runs read-only (ADR-004) and rate table versions immutable (ADR-003). They
/// are a second line of defence: the API already refuses these changes, and the triggers make sure a bug, a
/// script or a manual query can't either. Each raises SQLSTATE 45000 with a message saying what was refused.
/// </summary>
internal static class Triggers
{
    private const string Approved = "SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT =";

    public static readonly string[] Create =
    [
        $"""
        CREATE TRIGGER trg_pay_runs_no_update_approved BEFORE UPDATE ON pay_runs FOR EACH ROW
        BEGIN
            IF OLD.Status = 'Approved' THEN {Approved} 'An approved pay run is read-only.'; END IF;
        END
        """,
        $"""
        CREATE TRIGGER trg_pay_runs_no_delete_approved BEFORE DELETE ON pay_runs FOR EACH ROW
        BEGIN
            IF OLD.Status = 'Approved' THEN {Approved} 'An approved pay run can''t be deleted.'; END IF;
        END
        """,
        .. ForChild("payslips", "NEW.PayRunId", "OLD.PayRunId"),
        .. ForChild("pay_run_rate_tables", "NEW.PayRunId", "OLD.PayRunId"),
        .. ForChild(
            "payslip_lines",
            "(SELECT PayRunId FROM payslips WHERE Id = NEW.PayslipId)",
            "(SELECT PayRunId FROM payslips WHERE Id = OLD.PayslipId)"),
        $"""
        CREATE TRIGGER trg_rate_tables_no_update BEFORE UPDATE ON rate_tables FOR EACH ROW
        BEGIN
            {Approved} 'Rate table versions can''t be changed; add a new version instead.';
        END
        """,
        $"""
        CREATE TRIGGER trg_rate_tables_no_delete BEFORE DELETE ON rate_tables FOR EACH ROW
        BEGIN
            {Approved} 'Rate table versions can''t be deleted.';
        END
        """,
    ];

    public static readonly string[] Names =
    [
        "trg_pay_runs_no_update_approved",
        "trg_pay_runs_no_delete_approved",
        .. new[] { "payslips", "pay_run_rate_tables", "payslip_lines" }
            .SelectMany(t => new[] { $"trg_{t}_insert", $"trg_{t}_update", $"trg_{t}_delete" }),
        "trg_rate_tables_no_update",
        "trg_rate_tables_no_delete",
    ];

    /// <summary>Insert, update and delete triggers on a table whose rows belong to a pay run.</summary>
    private static IEnumerable<string> ForChild(string table, string newRun, string oldRun)
    {
        string Body(string run) =>
            $"IF (SELECT Status FROM pay_runs WHERE Id = {run}) = 'Approved' THEN {Approved} 'This belongs to an approved pay run and is read-only.'; END IF;";
        yield return $"CREATE TRIGGER trg_{table}_insert BEFORE INSERT ON {table} FOR EACH ROW BEGIN {Body(newRun)} END";
        yield return $"CREATE TRIGGER trg_{table}_update BEFORE UPDATE ON {table} FOR EACH ROW BEGIN {Body(oldRun)} {Body(newRun)} END";
        yield return $"CREATE TRIGGER trg_{table}_delete BEFORE DELETE ON {table} FOR EACH ROW BEGIN {Body(oldRun)} END";
    }
}
