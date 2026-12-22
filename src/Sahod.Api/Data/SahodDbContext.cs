using Microsoft.EntityFrameworkCore;

namespace Sahod.Api.Data;

/// <summary>The payroll database. Tables arrive with the features that need them (employees, timesheets, pay runs).</summary>
public sealed class SahodDbContext(DbContextOptions<SahodDbContext> options) : DbContext(options);
