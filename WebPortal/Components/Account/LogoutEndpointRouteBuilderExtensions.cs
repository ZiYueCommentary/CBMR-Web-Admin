using System.Security.Claims;
using CbmrWebAdmin.WebPortal.Data;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;

namespace CbmrWebAdmin.WebPortal.Components.Account;

internal static class LogoutEndpointRouteBuilderExtensions
{
    public static IEndpointConventionBuilder MapLogoutEndpoint(this IEndpointRouteBuilder endpoints)
    {
        ArgumentNullException.ThrowIfNull(endpoints);

        return endpoints.MapPost("/Account/Logout", async (
            ClaimsPrincipal user,
            HttpContext httpContext,
            [FromServices] SignInManager<ApplicationUser> signInManager,
            [FromServices] PortalSessions sessions,
            [FromServices] AuditLogger auditLogger,
            [FromForm] string? returnUrl = null) =>
        {
            await sessions.RevokeAsync(user, httpContext.RequestAborted);
            await signInManager.SignOutAsync();
            if (user.Identity?.IsAuthenticated == true)
                await auditLogger.WriteAsync(AuditActions.Logout, userName: user.Identity.Name, httpContext: httpContext);
            string destination = "~/" + (returnUrl ?? string.Empty).TrimStart('/');
            return TypedResults.LocalRedirect(RedirectHttpResult.IsLocalUrl(destination) ? destination : "~/");
        }).RequireAuthorization();
    }
}