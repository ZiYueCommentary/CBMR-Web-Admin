using Microsoft.AspNetCore.Components;

namespace CbmrWebAdmin.WebPortal.Components.Account;

internal sealed class IdentityRedirectManager(NavigationManager navigationManager)
{
    public void RedirectTo(string? uri)
    {
        Uri appBase = new(navigationManager.BaseUri);
        bool isLocal = Uri.TryCreate(appBase, uri, out Uri? destination) &&
                       string.Equals(appBase.GetLeftPart(UriPartial.Authority), destination.GetLeftPart(UriPartial.Authority),
                           StringComparison.OrdinalIgnoreCase) && appBase.IsBaseOf(destination);
        navigationManager.NavigateTo(isLocal ? destination!.AbsoluteUri : appBase.AbsoluteUri);
    }
}