using System.Collections;
using System.Globalization;
using System.Resources;
using CbmrWebAdmin.Shared;
using CbmrWebAdmin.WebPortal.Resources;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Localization;
using Microsoft.EntityFrameworkCore;

namespace CbmrWebAdmin.WebPortal.Data;

internal sealed record AccountPreferences(string? Culture, string? TimeZoneId)
{
    internal static readonly string[] SupportedCultures = [.. PlayerLanguages.Supported];

    private static readonly Lazy<IReadOnlyDictionary<string, int>> LazyTranslationProgress = new(ComputeTranslationProgress);

    internal static IReadOnlyDictionary<string, int> TranslationProgress => LazyTranslationProgress.Value;

    private static IReadOnlyDictionary<string, int> ComputeTranslationProgress()
    {
        ResourceManager manager = new(typeof(SharedResource));
        HashSet<string> baseKeys = new(StringComparer.Ordinal);
        if (manager.GetResourceSet(CultureInfo.InvariantCulture, createIfNotExists: true, tryParents: false) is { } neutralSet)
        {
            foreach (DictionaryEntry entry in neutralSet)
            {
                if (entry.Key is string key && entry.Value is string value && !string.IsNullOrWhiteSpace(value))
                    baseKeys.Add(key);
            }
        }

        Dictionary<string, int> progress = new(StringComparer.Ordinal);
        foreach (string culture in SupportedCultures)
        {
            if (culture.Equals("en", StringComparison.OrdinalIgnoreCase))
            {
                progress[culture] = 100;
                continue;
            }

            int translated = 0;
            try
            {
                if (manager.GetResourceSet(CultureInfo.GetCultureInfo(culture), createIfNotExists: true, tryParents: false) is { } set)
                {
                    foreach (DictionaryEntry entry in set)
                    {
                        if (entry.Key is string key && baseKeys.Contains(key) &&
                            entry.Value is string value && !string.IsNullOrWhiteSpace(value))
                            translated++;
                    }
                }
            }
            catch (MissingManifestResourceException)
            {
            }

            progress[culture] = PlayerLanguages.CalculateCompletionPercent(translated, baseKeys.Count);
        }

        return progress;
    }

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
