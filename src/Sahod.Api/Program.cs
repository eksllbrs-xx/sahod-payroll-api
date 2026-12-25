using System.Text.Json.Serialization;
using Microsoft.EntityFrameworkCore;
using Sahod.Api.Data;
using Sahod.Api.Features.Auth;
using Sahod.Api.Features.Employees;
using Sahod.Api.Features.Holidays;
using Sahod.Api.Features.PayRuns;
using Sahod.Api.Features.Payslips;
using Sahod.Api.Features.Reports;
using Sahod.Api.Features.RateTables;
using Sahod.Api.Features.TaxSummaries;
using Sahod.Api.Features.Timesheets;
using Sahod.Api.Features.Users;
using Sahod.Api.Infrastructure;
using Sahod.Api.Infrastructure.Auth;
using Scalar.AspNetCore;
using Serilog;

var builder = WebApplication.CreateBuilder(args);

// Structured logging; levels and sinks come from the "Serilog" section of configuration.
builder.Services.AddSerilog((services, logger) => logger
    .ReadFrom.Configuration(builder.Configuration)
    .ReadFrom.Services(services)
    .Enrich.FromLogContext());

var connectionString = builder.Configuration.GetConnectionString("SahodDb")
    ?? throw new InvalidOperationException(
        "Connection string 'SahodDb' is missing. Set ConnectionStrings__SahodDb (see README).");
builder.Services.AddDbContext<SahodDbContext>(options => options.UseMySQL(connectionString));
builder.Services.AddHostedService<DatabaseInitializer>();

// One clock for the whole app, so tests can control time.
builder.Services.AddSingleton(TimeProvider.System);

// Every error response uses the RFC 9457 ProblemDetails format.
builder.Services.AddProblemDetails();
builder.Services.AddExceptionHandler<PayrollRuleExceptionHandler>();
builder.Services.ConfigureHttpJsonOptions(o => o.SerializerOptions.Converters.Add(new JsonStringEnumConverter(allowIntegerValues: false)));
builder.Services.AddValidation();
builder.Services.AddOpenApi(options => options.AddDocumentTransformer<BearerSecuritySchemeTransformer>());
builder.Services.AddSahodHealthChecks();
builder.Services.AddSahodAuth();
builder.Services.AddScoped<PayRunService>();

// QuestPDF's Community license: free for open-source projects and individuals (see its LICENSE.md).
QuestPDF.Settings.License = QuestPDF.Infrastructure.LicenseType.Community;

var app = builder.Build();

app.UseExceptionHandler();
app.UseStatusCodePages();
app.UseSerilogRequestLogging();

app.UseAuthentication();
app.UseAuthorization();
app.UseRateLimiter();

if (app.Environment.IsDevelopment())
{
    app.MapOpenApi();
    app.MapScalarApiReference(); // interactive API docs at /scalar
}

app.MapSahodHealthChecks();
app.MapAuthEndpoints();
app.MapUserEndpoints();
app.MapEmployeeEndpoints();
app.MapHolidayEndpoints();
app.MapTimesheetEndpoints();
app.MapRateTableEndpoints();
app.MapPayRunEndpoints();
app.MapPayslipEndpoints();
app.MapReportEndpoints();
app.MapTaxSummaryEndpoints();

app.Run();

// Exposes the implicit Program class to WebApplicationFactory in the integration tests.
public partial class Program;
