using System.Security.Claims;
using CbmrWebAdmin.WebPortal.Data;
using Microsoft.AspNetCore.Components.Authorization;
using Microsoft.AspNetCore.Components.Server;

namespace CbmrWebAdmin.WebPortal.Components.Account;

internal sealed class IdentityRevalidatingAuthenticationStateProvider(
    ILoggerFactory loggerFactory,
    PortalSessions sessions)
    : RevalidatingServerAuthenticationStateProvider(loggerFactory)
{
    protected override TimeSpan RevalidationInterval => TimeSpan.FromSeconds(15);

    public override async Task<AuthenticationState> GetAuthenticationStateAsync()
    {
        AuthenticationState state = await base.GetAuthenticationStateAsync();
        if (state.User.Identity?.IsAuthenticated != true ||
            await ValidateAuthenticationStateAsync(state, CancellationToken.None))
            return state;

        return new AuthenticationState(new ClaimsPrincipal(new ClaimsIdentity()));
    }

    protected override async Task<bool> ValidateAuthenticationStateAsync(
        AuthenticationState authenticationState, CancellationToken cancellationToken) =>
        await sessions.GetCurrentUserAsync(authenticationState.User, cancellationToken) is not null;
}