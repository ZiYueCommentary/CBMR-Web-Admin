using System.Collections.Concurrent;
using System.Diagnostics;
using System.Security.Claims;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace CbmrWebAdmin.WebPortal.Data;

internal sealed class PortalSessions(IServiceScopeFactory scopeFactory, IOptions<IdentityOptions> identityOptions)
{
    private const string SessionIdClaim = "portal-session-id";
    private static readonly TimeSpan ValidationCacheDuration = TimeSpan.FromSeconds(5);

    private sealed record CachedSession(string UserId, string SecurityStamp, ApplicationUser User, DateTime ExpiresUtc, long CachedAt);
    private readonly ConcurrentDictionary<string, CachedSession> _cache = new(StringComparer.Ordinal);

    internal static void ConfigureCookie(CookieAuthenticationOptions options)
    {
        options.Events.OnSigningIn = async context =>
        {
            var sessions = context.HttpContext.RequestServices.GetRequiredService<PortalSessions>();
            await sessions.CreateAsync(context.Principal!, context.Properties.ExpiresUtc!.Value.UtcDateTime,
                context.HttpContext.RequestAborted);
        };
        options.Events.OnCheckSlidingExpiration = async context =>
        {
            if (!context.ShouldRenew || context.Properties.IssuedUtc is not { } issued ||
                context.Properties.ExpiresUtc is not { } expires) return;

            var sessions = context.HttpContext.RequestServices.GetRequiredService<PortalSessions>();
            DateTime now = (context.Options.TimeProvider ?? TimeProvider.System).GetUtcNow().UtcDateTime;
            await sessions.ExtendAsync(context.Principal, now, now + (expires - issued),
                context.HttpContext.RequestAborted);
        };
        options.Events.OnValidatePrincipal = async context =>
        {
            var services = context.HttpContext.RequestServices;
            var sessions = services.GetRequiredService<PortalSessions>();
            var user = await sessions.GetCurrentUserAsync(context.Principal, context.HttpContext.RequestAborted);
            if (user is null)
            {
                context.RejectPrincipal();
                await context.HttpContext.SignOutAsync(context.Scheme.Name);
                return;
            }

            if (context.Principal!.Identity?.Name != user.UserName)
            {
                var factory = services.GetRequiredService<IUserClaimsPrincipalFactory<ApplicationUser>>();
                var principal = await factory.CreateAsync(user);
                ((ClaimsIdentity)principal.Identity!).AddClaim(context.Principal.FindFirst(SessionIdClaim)!);
                context.ReplacePrincipal(principal);
                context.ShouldRenew = true;
            }
        };
    }

    internal void InvalidateUser(string userId)
    {
        foreach (var (sessionId, entry) in _cache)
        {
            if (entry.UserId == userId) _cache.TryRemove(sessionId, out _);
        }
    }

    private async Task CreateAsync(ClaimsPrincipal principal, DateTime expiresUtc, CancellationToken cancellationToken)
    {
        var identity = (ClaimsIdentity)principal.Identity!;
        var session = new PortalSession
        {
            Id = Guid.NewGuid().ToString("N"),
            UserId = principal.FindFirstValue(identityOptions.Value.ClaimsIdentity.UserIdClaimType)!,
            ExpiresUtc = expiresUtc
        };

        await using var scope = scopeFactory.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        DateTime now = DateTime.UtcNow;
        await db.PortalSessions.Where(row => row.ExpiresUtc <= now).ExecuteDeleteAsync(cancellationToken);
        db.PortalSessions.Add(session);
        await db.SaveChangesAsync(cancellationToken);
        identity.AddClaim(new Claim(SessionIdClaim, session.Id));
    }

    private async Task ExtendAsync(ClaimsPrincipal? principal, DateTime now, DateTime expiresUtc,
        CancellationToken cancellationToken)
    {
        if (principal?.FindFirstValue(SessionIdClaim) is not { } sessionId) return;

        await using var scope = scopeFactory.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        await db.PortalSessions.Where(session => session.Id == sessionId &&
                                                session.ExpiresUtc > now && session.ExpiresUtc < expiresUtc)
            .ExecuteUpdateAsync(update => update.SetProperty(session => session.ExpiresUtc, expiresUtc), cancellationToken);
        _cache.TryRemove(sessionId, out _);
    }

    internal async Task RevokeAsync(ClaimsPrincipal principal, CancellationToken cancellationToken)
    {
        if (principal.FindFirstValue(SessionIdClaim) is not { } sessionId) return;

        _cache.TryRemove(sessionId, out _);
        await using var scope = scopeFactory.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        await db.PortalSessions.Where(session => session.Id == sessionId).ExecuteDeleteAsync(cancellationToken);
    }

    internal async Task<ApplicationUser?> GetCurrentUserAsync(ClaimsPrincipal? principal, CancellationToken cancellationToken)
    {
        var claims = identityOptions.Value.ClaimsIdentity;
        if (principal?.Identity?.IsAuthenticated != true ||
            principal.FindFirstValue(SessionIdClaim) is not { } sessionId ||
            principal.FindFirstValue(claims.UserIdClaimType) is not { } userId ||
            principal.FindFirstValue(claims.SecurityStampClaimType) is not { } securityStamp)
            return null;

        DateTime now = DateTime.UtcNow;
        if (_cache.TryGetValue(sessionId, out CachedSession? cached) &&
            Stopwatch.GetElapsedTime(cached.CachedAt) < ValidationCacheDuration &&
            cached.ExpiresUtc > now &&
            cached.UserId == userId &&
            cached.SecurityStamp == securityStamp &&
            MatchesRoleClaims(principal, cached.User))
        {
            return cached.User;
        }

        await using var scope = scopeFactory.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        var row = await db.PortalSessions.AsNoTracking()
            .Where(session => session.Id == sessionId && session.UserId == userId && session.ExpiresUtc > now &&
                              session.User.SecurityStamp == securityStamp)
            .Select(session => new { session.User, session.ExpiresUtc })
            .SingleOrDefaultAsync(cancellationToken);
        if (row is null || !MatchesRoleClaims(principal, row.User))
        {
            _cache.TryRemove(sessionId, out _);
            return null;
        }

        _cache[sessionId] = new CachedSession(userId, securityStamp, row.User, row.ExpiresUtc, Stopwatch.GetTimestamp());
        return row.User;
    }

    private static bool MatchesRoleClaims(ClaimsPrincipal principal, ApplicationUser user) =>
        principal.HasClaim(AdminPermissions.PrimaryAdminClaim, "true") == user.IsPrimaryAdmin &&
        principal.IsPatroller() == (!user.IsPrimaryAdmin && user.IsPatroller) &&
        principal.IsOperator() == (!user.IsPrimaryAdmin && !user.IsPatroller && user.IsOperator);
}
