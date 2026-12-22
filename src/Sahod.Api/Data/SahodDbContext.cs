using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage.ValueConversion;
using Sahod.Domain.Calendar;
using Sahod.Domain.Employees;
using Sahod.Domain.PayRuns;
using Sahod.Domain.Timesheets;
using Sahod.Domain.Users;

namespace Sahod.Api.Data;

public sealed class SahodDbContext(DbContextOptions<SahodDbContext> options) : DbContext(options)
{
    public DbSet<User> Users => Set<User>();

    public DbSet<Employee> Employees => Set<Employee>();

    public DbSet<Salary> Salaries => Set<Salary>();

    public DbSet<Holiday> Holidays => Set<Holiday>();

    public DbSet<TimesheetEntry> TimesheetEntries => Set<TimesheetEntry>();

    public DbSet<AuditEntry> AuditEntries => Set<AuditEntry>();

    public DbSet<RateTableVersion> RateTables => Set<RateTableVersion>();

    public DbSet<PayRun> PayRuns => Set<PayRun>();

    public DbSet<PayRunRateTable> PayRunRateTables => Set<PayRunRateTable>();

    public DbSet<Payslip> Payslips => Set<Payslip>();

    public DbSet<PayslipLineEntry> PayslipLines => Set<PayslipLineEntry>();

    protected override void OnModelCreating(ModelBuilder modelBuilder) =>
        modelBuilder.ApplyConfigurationsFromAssembly(typeof(SahodDbContext).Assembly);

    protected override void ConfigureConventions(ModelConfigurationBuilder configurationBuilder)
    {
        // MySQL DATETIME has no time zone. Everything is stored as UTC, so mark values read back as UTC.
        configurationBuilder.Properties<DateTime>().HaveConversion<UtcDateTimeConverter>();
        configurationBuilder.Properties<DateTime?>().HaveConversion<NullableUtcDateTimeConverter>();

        // MySql.EntityFrameworkCore writes DateOnly to a DATE column but reads it back as a DateTime, which throws
        // InvalidCastException. Converting to DateTime (still a DATE column) avoids that (ADR-008).
        configurationBuilder.Properties<DateOnly>().HaveConversion<DateOnlyConverter>().HaveColumnType("date");
        configurationBuilder.Properties<DateOnly?>().HaveConversion<NullableDateOnlyConverter>().HaveColumnType("date");

        // Peso amounts and hours: exact decimals, never floating point (ADR-002).
        configurationBuilder.Properties<decimal>().HavePrecision(12, 2);
    }

    private sealed class UtcDateTimeConverter() : ValueConverter<DateTime, DateTime>(
        v => v.ToUniversalTime(),
        v => DateTime.SpecifyKind(v, DateTimeKind.Utc));

    private sealed class DateOnlyConverter() : ValueConverter<DateOnly, DateTime>(
        v => v.ToDateTime(TimeOnly.MinValue),
        v => DateOnly.FromDateTime(v));

    private sealed class NullableDateOnlyConverter() : ValueConverter<DateOnly?, DateTime?>(
        v => v.HasValue ? v.Value.ToDateTime(TimeOnly.MinValue) : null,
        v => v.HasValue ? DateOnly.FromDateTime(v.Value) : null);

    private sealed class NullableUtcDateTimeConverter() : ValueConverter<DateTime?, DateTime?>(
        v => v.HasValue ? v.Value.ToUniversalTime() : v,
        v => v.HasValue ? DateTime.SpecifyKind(v.Value, DateTimeKind.Utc) : v);
}
