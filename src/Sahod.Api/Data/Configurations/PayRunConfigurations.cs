using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.ChangeTracking;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Sahod.Domain.Employees;
using Sahod.Domain.PayRuns;
using Sahod.Domain.Users;

namespace Sahod.Api.Data.Configurations;

internal sealed class RateTableVersionConfiguration : IEntityTypeConfiguration<RateTableVersion>
{
    public void Configure(EntityTypeBuilder<RateTableVersion> builder)
    {
        builder.ToTable("rate_tables");
        builder.Property(r => r.Kind).HasConversion<string>().HasMaxLength(20);
        builder.HasIndex(r => new { r.Kind, r.EffectiveFrom }).IsUnique();
        builder.Property(r => r.Json).HasColumnType("json");
        builder.HasOne<User>().WithMany().HasForeignKey(r => r.CreatedBy).OnDelete(DeleteBehavior.Restrict);
    }
}

internal sealed class PayRunConfiguration : IEntityTypeConfiguration<PayRun>
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    public void Configure(EntityTypeBuilder<PayRun> builder)
    {
        builder.ToTable("pay_runs", t =>
        {
            t.HasCheckConstraint("CK_pay_runs_status", "Status IN ('Draft', 'Approved')");
            t.HasCheckConstraint("CK_pay_runs_approval",
                "(Status = 'Draft' AND ApprovedBy IS NULL AND ApprovedUtc IS NULL) OR (Status = 'Approved' AND ApprovedBy IS NOT NULL AND ApprovedUtc IS NOT NULL)");
            // Separation of duties, in the database as well as in code (ADR-004).
            t.HasCheckConstraint("CK_pay_runs_second_person", "ApprovedBy IS NULL OR ApprovedBy <> PreparedBy");
            t.HasCheckConstraint("CK_pay_runs_period", "PeriodEnd > PeriodStart AND DAY(PeriodStart) IN (1, 16)");
        });
        builder.HasIndex(r => r.PeriodStart).IsUnique();
        builder.Property(r => r.Status).HasConversion<string>().HasMaxLength(20);
        builder.Property(r => r.InputsHash).HasMaxLength(64).IsFixedLength();
        builder.Property(r => r.Version).IsConcurrencyToken();
        builder.Ignore(r => r.Period);
        builder.Property(r => r.Exclusions)
            .HasColumnType("json")
            .HasConversion(
                v => JsonSerializer.Serialize(v, Json),
                v => JsonSerializer.Deserialize<List<Exclusion>>(v, Json) ?? new List<Exclusion>(),
                new ValueComparer<IReadOnlyList<Exclusion>>((a, b) => a!.SequenceEqual(b!), v => v.Count, v => v.ToList()));
        builder.HasOne<User>().WithMany().HasForeignKey(r => r.PreparedBy).OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<User>().WithMany().HasForeignKey(r => r.ApprovedBy).OnDelete(DeleteBehavior.Restrict);
    }
}

internal sealed class PayRunRateTableConfiguration : IEntityTypeConfiguration<PayRunRateTable>
{
    public void Configure(EntityTypeBuilder<PayRunRateTable> builder)
    {
        builder.ToTable("pay_run_rate_tables");
        builder.HasKey(x => new { x.PayRunId, x.RateTableId });
        builder.HasOne<PayRun>().WithMany().HasForeignKey(x => x.PayRunId).OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<RateTableVersion>().WithMany().HasForeignKey(x => x.RateTableId).OnDelete(DeleteBehavior.Restrict);
    }
}

internal sealed class PayslipConfiguration : IEntityTypeConfiguration<Payslip>
{
    public void Configure(EntityTypeBuilder<Payslip> builder)
    {
        builder.ToTable("payslips", t => t.HasCheckConstraint("CK_payslips_net", "Net = Gross - Deductions AND Net >= 0"));
        builder.HasIndex(p => new { p.PayRunId, p.EmployeeId }).IsUnique();
        builder.Property(p => p.EmployeeNo).HasMaxLength(Employee.EmployeeNoMaxLength);
        builder.Property(p => p.EmployeeName).HasMaxLength(Employee.NameMaxLength);
        builder.HasOne<PayRun>().WithMany().HasForeignKey(p => p.PayRunId).OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<Employee>().WithMany().HasForeignKey(p => p.EmployeeId).OnDelete(DeleteBehavior.Restrict);
        builder.HasMany(p => p.Lines).WithOne().HasForeignKey(l => l.PayslipId).OnDelete(DeleteBehavior.Restrict);
        builder.Navigation(p => p.Lines).HasField("_lines");
    }
}

internal sealed class PayslipLineEntryConfiguration : IEntityTypeConfiguration<PayslipLineEntry>
{
    public void Configure(EntityTypeBuilder<PayslipLineEntry> builder)
    {
        builder.ToTable("payslip_lines");
        builder.HasIndex(l => new { l.PayslipId, l.Sequence }).IsUnique();
        builder.Property(l => l.Code).HasMaxLength(PayslipLineEntry.CodeMaxLength);
        builder.Property(l => l.Description).HasMaxLength(PayslipLineEntry.DescriptionMaxLength);
        builder.Property(l => l.Kind).HasConversion<string>().HasMaxLength(30);
        builder.Property(l => l.Quantity).HasPrecision(8, 2);
        builder.Property(l => l.Rate).HasPrecision(14, 6);
    }
}
