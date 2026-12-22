using System.Security.Claims;
using Microsoft.IdentityModel.JsonWebTokens;

namespace Sahod.Api.Infrastructure.Auth;

public static class ClaimsPrincipalExtensions
{
    public static Guid GetUserId(this ClaimsPrincipal principal) =>
        Guid.Parse(principal.FindFirstValue(JwtRegisteredClaimNames.Sub)
            ?? throw new InvalidOperationException("The signed-in user has no 'sub' claim."));
}
