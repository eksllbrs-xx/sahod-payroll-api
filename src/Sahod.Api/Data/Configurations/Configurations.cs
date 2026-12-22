using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Sahod.Domain.Calendar;
using Sahod.Domain.Employees;
using Sahod.Domain.Timesheets;
using Sahod.Domain.Users;

namespace Sahod.Api.Data.Configurations;

internal sealed class UserConfiguration : IEntityTypeConfiguration<User>
{
    public void Configure(EntityTypeBuilder<User> builder)
    {
        builder.ToTable("users");
        builder.Property(u => u.Email).HasMaxLength(User.EmailMaxLength);
        builder.HasIndex(u => u.Email).IsUnique();
        builder.Property(u => u.FullName).HasMaxLength(User.FullNameMaxLength);
        builder.Property(u => u.PasswordHash).HasMaxLength(200);
        builder.Property(u => u.Role).HasConversion<string>().HasMaxLength(20);
    }
}

internal sealed class EmployeeConfiguration : IEntityTypeConfiguration<Employee>
{
    public void Configure(EntityTypeBuilder<Employee> builder)
    {
        builder.ToTable("employees", t =>
        {
            // Bits 0–6 are Sunday to Saturday; at least one rest day.
            t.HasCheckConstraint("CK_employees_rest_days", "RestDayMask BETWEEN 1 AND 127");
            t.HasCheckConstraint("CK_employees_dates", "EndedOn IS NULL OR EndedOn >= HiredOn");
        });
        builder.Property(e => e.EmployeeNo).HasMaxLength(Employee.EmployeeNoMaxLength);
        builder.HasIndex(e => e.EmployeeNo).IsUnique();
        builder.Property(e => e.FullName).HasMaxLength(Employee.NameMaxLength);
        builder.Property(e => e.Email).HasMaxLength(User.EmailMaxLength);
        builder.Ignore(e => e.RestDays);

        // At most one employee per user account (MySQL allows many NULLs in a unique index).
        builder.HasIndex(e => e.UserId).IsUnique();
        builder.HasOne<User>().WithOne().HasForeignKey<Employee>(e => e.UserId).OnDelete(DeleteBehavior.Restrict);

        builder.HasMany(e => e.Salaries).WithOne().HasForeignKey(s => s.EmployeeId).OnDelete(DeleteBehavior.Restrict);
        builder.Navigation(e => e.Salaries).HasField("_salaries");
    }
}

internal sealed class SalaryConfiguration : IEntityTypeConfiguration<Salary>
{
    public void Configure(EntityTypeBuilder<Salary> builder)
    {
        builder.ToTable("salaries", t => t.HasCheckConstraint("CK_salaries_positive", "MonthlyBasic > 0"));
        builder.HasIndex(s => new { s.EmployeeId, s.EffectiveFrom }).IsUnique();
        builder.HasOne<User>().WithMany().HasForeignKey(s => s.CreatedBy).OnDelete(DeleteBehavior.Restrict);
    }
}

internal sealed class HolidayConfiguration : IEntityTypeConfiguration<Holiday>
{
    public void Configure(EntityTypeBuilder<Holiday> builder)
    {
        builder.ToTable("holidays");
        builder.HasKey(h => h.Date);
        builder.Property(h => h.Kind).HasConversion<string>().HasMaxLength(20);
        builder.Property(h => h.Name).HasMaxLength(Holiday.NameMaxLength);
    }
}

internal sealed class TimesheetEntryConfiguration : IEntityTypeConfiguration<TimesheetEntry>
{
    public void Configure(EntityTypeBuilder<TimesheetEntry> builder)
    {
        builder.ToTable("timesheet_entries", t =>
        {
            t.HasCheckConstraint("CK_timesheet_regular", "RegularHours BETWEEN 0 AND 8");
            t.HasCheckConstraint("CK_timesheet_hours", "OvertimeHours >= 0 AND NightHours >= 0 AND RegularHours + OvertimeHours <= 24");
            t.HasCheckConstraint("CK_timesheet_night", "NightHours <= RegularHours + OvertimeHours");
            t.HasCheckConstraint("CK_timesheet_absent", "Absent = FALSE OR (RegularHours = 0 AND OvertimeHours = 0)");
        });
        builder.HasIndex(e => new { e.EmployeeId, e.WorkDate }).IsUnique();
        foreach (var hours in new[] { nameof(TimesheetEntry.RegularHours), nameof(TimesheetEntry.OvertimeHours), nameof(TimesheetEntry.NightHours) })
        {
            builder.Property<decimal>(hours).HasPrecision(4, 2);
        }

        builder.HasOne<Employee>().WithMany().HasForeignKey(e => e.EmployeeId).OnDelete(DeleteBehavior.Restrict);
    }
}

internal sealed class AuditEntryConfiguration : IEntityTypeConfiguration<AuditEntry>
{
    public void Configure(EntityTypeBuilder<AuditEntry> builder)
    {
        builder.ToTable("audit_entries");
        builder.Property(a => a.Entity).HasMaxLength(40);
        builder.Property(a => a.EntityId).HasMaxLength(40);
        builder.Property(a => a.Action).HasMaxLength(40);
        builder.Property(a => a.DetailsJson).HasColumnType("json");
        builder.HasIndex(a => new { a.Entity, a.EntityId });
    }
}
