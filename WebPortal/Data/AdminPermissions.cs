using System.Security.Claims;

namespace CbmrWebAdmin.WebPortal.Data;

public static class AdminPermissions
{
    public const string FullModeration = "FullModeration";
    public const string PatrollerClaim = "patroller";

    public static bool IsPatroller(this ClaimsPrincipal user) => user.HasClaim(PatrollerClaim, "true");

    public static bool CanUseFullModeration(this ClaimsPrincipal user) =>
        user.Identity?.IsAuthenticated == true && !user.IsPatroller();

    public static string UserId(this ClaimsPrincipal user) =>
        user.Identity?.IsAuthenticated == true && user.FindFirstValue(ClaimTypes.NameIdentifier) is { Length: > 0 } id
            ? id
            : throw new UnauthorizedAccessException();

    public static string? ModerationIssuerFilter(this ClaimsPrincipal user)
    {
        string id = user.UserId();
        return user.IsPatroller() ? id : null;
    }
}
