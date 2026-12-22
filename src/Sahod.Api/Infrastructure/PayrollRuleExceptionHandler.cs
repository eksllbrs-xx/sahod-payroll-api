using Microsoft.AspNetCore.Diagnostics;
using Sahod.Domain;

namespace Sahod.Api.Infrastructure;

/// <summary>Turns a broken pay rule into a 400 ProblemDetails response with the rule's message.</summary>
public sealed class PayrollRuleExceptionHandler(IProblemDetailsService problemDetails) : IExceptionHandler
{
    public async ValueTask<bool> TryHandleAsync(HttpContext httpContext, Exception exception, CancellationToken cancellationToken)
    {
        if (exception is not PayrollRuleException rule)
        {
            return false;
        }

        httpContext.Response.StatusCode = StatusCodes.Status400BadRequest;
        return await problemDetails.TryWriteAsync(new ProblemDetailsContext
        {
            HttpContext = httpContext,
            Exception = exception,
            ProblemDetails = { Status = StatusCodes.Status400BadRequest, Title = "Payroll rule broken", Detail = rule.Message },
        });
    }
}
