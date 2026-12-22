using System;
using Microsoft.EntityFrameworkCore.Migrations;
using MySql.EntityFrameworkCore.Metadata;

#nullable disable

namespace Sahod.Api.Data.Migrations
{
    /// <inheritdoc />
    public partial class PayRuns : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "pay_runs",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "char(36)", nullable: false),
                    PeriodStart = table.Column<DateTime>(type: "date", nullable: false),
                    PeriodEnd = table.Column<DateTime>(type: "date", nullable: false),
                    Status = table.Column<string>(type: "varchar(20)", maxLength: 20, nullable: false),
                    PreparedBy = table.Column<Guid>(type: "char(36)", nullable: false),
                    PreparedUtc = table.Column<DateTime>(type: "datetime(6)", nullable: false),
                    ApprovedBy = table.Column<Guid>(type: "char(36)", nullable: true),
                    ApprovedUtc = table.Column<DateTime>(type: "datetime(6)", nullable: true),
                    CreatedUtc = table.Column<DateTime>(type: "datetime(6)", nullable: false),
                    Exclusions = table.Column<string>(type: "json", nullable: false),
                    InputsHash = table.Column<string>(type: "char(64)", fixedLength: true, maxLength: 64, nullable: false),
                    Version = table.Column<int>(type: "int", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_pay_runs", x => x.Id);
                    table.CheckConstraint("CK_pay_runs_approval", "(Status = 'Draft' AND ApprovedBy IS NULL AND ApprovedUtc IS NULL) OR (Status = 'Approved' AND ApprovedBy IS NOT NULL AND ApprovedUtc IS NOT NULL)");
                    table.CheckConstraint("CK_pay_runs_period", "PeriodEnd > PeriodStart AND DAY(PeriodStart) IN (1, 16)");
                    table.CheckConstraint("CK_pay_runs_second_person", "ApprovedBy IS NULL OR ApprovedBy <> PreparedBy");
                    table.CheckConstraint("CK_pay_runs_status", "Status IN ('Draft', 'Approved')");
                    table.ForeignKey(
                        name: "FK_pay_runs_users_ApprovedBy",
                        column: x => x.ApprovedBy,
                        principalTable: "users",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_pay_runs_users_PreparedBy",
                        column: x => x.PreparedBy,
                        principalTable: "users",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                })
                .Annotation("MySQL:Charset", "utf8mb4");

            migrationBuilder.CreateTable(
                name: "rate_tables",
                columns: table => new
                {
                    Id = table.Column<int>(type: "int", nullable: false)
                        .Annotation("MySQL:ValueGenerationStrategy", MySQLValueGenerationStrategy.IdentityColumn),
                    Kind = table.Column<string>(type: "varchar(20)", maxLength: 20, nullable: false),
                    EffectiveFrom = table.Column<DateTime>(type: "date", nullable: false),
                    Json = table.Column<string>(type: "json", nullable: false),
                    CreatedBy = table.Column<Guid>(type: "char(36)", nullable: true),
                    CreatedUtc = table.Column<DateTime>(type: "datetime(6)", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_rate_tables", x => x.Id);
                    table.ForeignKey(
                        name: "FK_rate_tables_users_CreatedBy",
                        column: x => x.CreatedBy,
                        principalTable: "users",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                })
                .Annotation("MySQL:Charset", "utf8mb4");

            migrationBuilder.CreateTable(
                name: "payslips",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "char(36)", nullable: false),
                    PayRunId = table.Column<Guid>(type: "char(36)", nullable: false),
                    EmployeeId = table.Column<Guid>(type: "char(36)", nullable: false),
                    EmployeeNo = table.Column<string>(type: "varchar(20)", maxLength: 20, nullable: false),
                    EmployeeName = table.Column<string>(type: "varchar(100)", maxLength: 100, nullable: false),
                    MonthlyBasic = table.Column<decimal>(type: "decimal(12,2)", precision: 12, scale: 2, nullable: false),
                    TaxablePay = table.Column<decimal>(type: "decimal(12,2)", precision: 12, scale: 2, nullable: false),
                    Gross = table.Column<decimal>(type: "decimal(12,2)", precision: 12, scale: 2, nullable: false),
                    Deductions = table.Column<decimal>(type: "decimal(12,2)", precision: 12, scale: 2, nullable: false),
                    Net = table.Column<decimal>(type: "decimal(12,2)", precision: 12, scale: 2, nullable: false),
                    EmployerContributions = table.Column<decimal>(type: "decimal(12,2)", precision: 12, scale: 2, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_payslips", x => x.Id);
                    table.CheckConstraint("CK_payslips_net", "Net = Gross - Deductions AND Net >= 0");
                    table.ForeignKey(
                        name: "FK_payslips_employees_EmployeeId",
                        column: x => x.EmployeeId,
                        principalTable: "employees",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_payslips_pay_runs_PayRunId",
                        column: x => x.PayRunId,
                        principalTable: "pay_runs",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                })
                .Annotation("MySQL:Charset", "utf8mb4");

            migrationBuilder.CreateTable(
                name: "pay_run_rate_tables",
                columns: table => new
                {
                    PayRunId = table.Column<Guid>(type: "char(36)", nullable: false),
                    RateTableId = table.Column<int>(type: "int", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_pay_run_rate_tables", x => new { x.PayRunId, x.RateTableId });
                    table.ForeignKey(
                        name: "FK_pay_run_rate_tables_pay_runs_PayRunId",
                        column: x => x.PayRunId,
                        principalTable: "pay_runs",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_pay_run_rate_tables_rate_tables_RateTableId",
                        column: x => x.RateTableId,
                        principalTable: "rate_tables",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                })
                .Annotation("MySQL:Charset", "utf8mb4");

            migrationBuilder.CreateTable(
                name: "payslip_lines",
                columns: table => new
                {
                    Id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("MySQL:ValueGenerationStrategy", MySQLValueGenerationStrategy.IdentityColumn),
                    PayslipId = table.Column<Guid>(type: "char(36)", nullable: false),
                    Sequence = table.Column<int>(type: "int", nullable: false),
                    Code = table.Column<string>(type: "varchar(30)", maxLength: 30, nullable: false),
                    Description = table.Column<string>(type: "varchar(120)", maxLength: 120, nullable: false),
                    Kind = table.Column<string>(type: "varchar(30)", maxLength: 30, nullable: false),
                    Quantity = table.Column<decimal>(type: "decimal(8,2)", precision: 8, scale: 2, nullable: true),
                    Rate = table.Column<decimal>(type: "decimal(14,6)", precision: 14, scale: 6, nullable: true),
                    Amount = table.Column<decimal>(type: "decimal(12,2)", precision: 12, scale: 2, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_payslip_lines", x => x.Id);
                    table.ForeignKey(
                        name: "FK_payslip_lines_payslips_PayslipId",
                        column: x => x.PayslipId,
                        principalTable: "payslips",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                })
                .Annotation("MySQL:Charset", "utf8mb4");

            migrationBuilder.CreateIndex(
                name: "IX_pay_run_rate_tables_RateTableId",
                table: "pay_run_rate_tables",
                column: "RateTableId");

            migrationBuilder.CreateIndex(
                name: "IX_pay_runs_ApprovedBy",
                table: "pay_runs",
                column: "ApprovedBy");

            migrationBuilder.CreateIndex(
                name: "IX_pay_runs_PeriodStart",
                table: "pay_runs",
                column: "PeriodStart",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_pay_runs_PreparedBy",
                table: "pay_runs",
                column: "PreparedBy");

            migrationBuilder.CreateIndex(
                name: "IX_payslip_lines_PayslipId_Sequence",
                table: "payslip_lines",
                columns: new[] { "PayslipId", "Sequence" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_payslips_EmployeeId",
                table: "payslips",
                column: "EmployeeId");

            migrationBuilder.CreateIndex(
                name: "IX_payslips_PayRunId_EmployeeId",
                table: "payslips",
                columns: new[] { "PayRunId", "EmployeeId" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_rate_tables_CreatedBy",
                table: "rate_tables",
                column: "CreatedBy");

            migrationBuilder.CreateIndex(
                name: "IX_rate_tables_Kind_EffectiveFrom",
                table: "rate_tables",
                columns: new[] { "Kind", "EffectiveFrom" },
                unique: true);

            // ADR-004: approved pay runs, and everything they were computed with, are read-only in the database too.
            foreach (var sql in Triggers.Create)
            {
                migrationBuilder.Sql(sql);
            }
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            foreach (var name in Triggers.Names)
            {
                migrationBuilder.Sql($"DROP TRIGGER IF EXISTS {name};");
            }
            migrationBuilder.DropTable(
                name: "pay_run_rate_tables");

            migrationBuilder.DropTable(
                name: "payslip_lines");

            migrationBuilder.DropTable(
                name: "rate_tables");

            migrationBuilder.DropTable(
                name: "payslips");

            migrationBuilder.DropTable(
                name: "pay_runs");
        }
    }
}
