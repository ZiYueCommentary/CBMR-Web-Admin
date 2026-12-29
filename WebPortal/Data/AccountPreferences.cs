using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Localization;
using Microsoft.EntityFrameworkCore;

namespace CbmrWebAdmin.WebPortal.Data;

internal sealed record AccountPreferences(string? Culture, string? TimeZoneId)
{
    internal static readonly string[] SupportedCultures =
    [
        "en", "cs", "de", "es", "fa", "fr", "hu", "it", "ja", "ko", "pl", "pt-BR", "ru", "tr", "uk", "zh-Hans", "zh-Hant"
    ];

    internal static async Task<ProviderCultureResult?> LoadForRequestAsync(HttpContext context)
    {
        if (context.User.Identity?.IsAuthenticated != true ||
            context.RequestServices.GetRequiredService<UserManager<ApplicationUser>>().GetUserId(context.User) is not { } id)
            return null;

        ApplicationDbContext db = context.RequestServices.GetRequiredService<ApplicationDbContext>();
        AccountPreferences? preferences = await db.Users
            .Where(user => user.Id == id)
            .Select(user => new AccountPreferences(user.PreferredCulture, user.PreferredTimeZoneId))
            .SingleOrDefaultAsync(context.RequestAborted);
        context.Features.Set(preferences);

        return preferences?.Culture is { } culture && SupportedCultures.Contains(culture)
            ? new ProviderCultureResult(culture)
            : null;
    }
}
