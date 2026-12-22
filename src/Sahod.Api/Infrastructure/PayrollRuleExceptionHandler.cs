using Microsoft.AspNetCore.Diagnostics;
using Sahod.Domain;
using Sahod.Domain.PayRuns;

namespace Sahod.Api.Infrastructure;

/// <summary>
/// Turns domain exceptions into ProblemDetails: a broken pay rule is 400, an action that doesn't fit the pay run's
/// state (or touches an approved period) is 409, and approving your own run is 403.
/// </summary>
public sealed class PayrollRuleExceptionHandler(IProblemDetailsService problemDetails) : IExceptionHandler
{
    public async ValueTask<bool> TryHandleAsync(HttpContext httpContext, Exception exception, CancellationToken cancellationToken)
    {
        (int Status, string Title)? problem = exception switch
        {
            PayrollRuleException => (StatusCodes.Status400BadRequest, "Payroll rule broken"),
            PayRunStateException => (StatusCodes.Status409Conflict, "Not possible in this state"),
            SeparationOfDutiesException => (StatusCodes.Status403Forbidden, "Needs a second person"),
            _ => null,
        };
        if (problem is not { } p)
        {
            return false;
        }

        httpContext.Response.StatusCode = p.Status;
        return await problemDetails.TryWriteAsync(new ProblemDetailsContext
        {
            HttpContext = httpContext,
            Exception = exception,
            ProblemDetails = { Status = p.Status, Title = p.Title, Detail = exception.Message },
        });
    }
}
