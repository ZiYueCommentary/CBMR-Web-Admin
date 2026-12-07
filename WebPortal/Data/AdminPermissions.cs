using System.Security.Claims;

namespace CbmrWebAdmin.WebPortal.Data;

public static class AdminPermissions
{
    public const string FullModeration = "FullModeration";
    public const string Moderation = "Moderation";
    public const string DangerZone = "DangerZone";
    internal const string PrimaryAdminClaim = "primary-admin";
    public const string PatrollerClaim = "patroller";
    public const string OperatorClaim = "operator";

    public static bool IsPatroller(this ClaimsPrincipal user) => user.HasClaim(PatrollerClaim, "true");
    public static bool IsOperator(this ClaimsPrincipal user) => user.HasClaim(OperatorClaim, "true");

    public static bool CanModerate(this ClaimsPrincipal user) =>
        user.Identity?.IsAuthenticated == true && !user.IsOperator();

    public static bool CanUseFullModeration(this ClaimsPrincipal user) =>
        user.CanModerate() && !user.IsPatroller();

    public static bool CanUseDangerZone(this ClaimsPrincipal user) =>
        user.Identity?.IsAuthenticated == true && !user.IsPatroller();

    public static string UserId(this ClaimsPrincipal user) =>
        user.Identity?.IsAuthenticated == true && user.FindFirstValue(ClaimTypes.NameIdentifier) is { Length: > 0 } id
            ? id
            : throw new UnauthorizedAccessException();

    public static string? ModerationIssuerFilter(this ClaimsPrincipal user)
    {
        if (!user.CanModerate()) throw new UnauthorizedAccessException();
        string id = user.UserId();
        return user.IsPatroller() ? id : null;
    }
}
