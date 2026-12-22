using Microsoft.EntityFrameworkCore;
using Sahod.Api.Data;
using Sahod.Api.Infrastructure;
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

// Every error response uses the RFC 9457 ProblemDetails format.
builder.Services.AddProblemDetails();
builder.Services.AddExceptionHandler<PayrollRuleExceptionHandler>();
builder.Services.AddOpenApi();
builder.Services.AddSahodHealthChecks();

var app = builder.Build();

app.UseExceptionHandler();
app.UseStatusCodePages();
app.UseSerilogRequestLogging();

if (app.Environment.IsDevelopment())
{
    app.MapOpenApi();
    app.MapScalarApiReference(); // interactive API docs at /scalar
}

app.MapSahodHealthChecks();

app.Run();

// Exposes the implicit Program class to WebApplicationFactory in the integration tests.
public partial class Program;
