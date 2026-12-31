using System.Collections;
using System.Globalization;
using System.Resources;
using CbmrWebAdmin.Shared;
using CbmrWebAdmin.WebPortal.Resources;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Localization;
using Microsoft.EntityFrameworkCore;
using Microsoft.Net.Http.Headers;

namespace CbmrWebAdmin.WebPortal.Data;

internal sealed record AccountPreferences(string? Culture, string? TimeZoneId)
{
    internal static readonly string[] SupportedCultures = [.. PlayerLanguages.Supported];

    private static readonly Dictionary<string, string> SupportedCultureMap =
        SupportedCultures.ToDictionary(culture => culture, culture => culture, StringComparer.OrdinalIgnoreCase);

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

    internal static Task<ProviderCultureResult?> ResolveAcceptLanguageAsync(HttpContext context)
    {
        IList<StringWithQualityHeaderValue>? acceptLanguages = context.Request.GetTypedHeaders().AcceptLanguage;
        if (acceptLanguages is null || acceptLanguages.Count == 0)
            return Task.FromResult<ProviderCultureResult?>(null);

        foreach (StringWithQualityHeaderValue entry in acceptLanguages
                     .Select((value, index) => (value, index))
                     .Where(item => (item.value.Quality ?? 1.0) > 0)
                     .OrderByDescending(item => item.value.Quality ?? 1.0)
                     .ThenBy(item => item.index)
                     .Select(item => item.value))
        {
            if (TryMatchSupportedCulture(entry.Value.Value, out string matched))
                return Task.FromResult<ProviderCultureResult?>(new ProviderCultureResult(matched));
        }

        return Task.FromResult<ProviderCultureResult?>(null);
    }

    internal static bool TryMatchSupportedCulture(string? candidate, out string matched)
    {
        matched = string.Empty;
        if (string.IsNullOrWhiteSpace(candidate))
            return false;

        string trimmed = candidate.Trim();
        if (trimmed == "*")
            return false;

        if (SupportedCultureMap.TryGetValue(trimmed, out string? exact))
        {
            matched = exact;
            return true;
        }

        CultureInfo culture;
        try
        {
            culture = CultureInfo.GetCultureInfo(trimmed);
        }
        catch (CultureNotFoundException)
        {
            return false;
        }

        for (CultureInfo current = culture; !string.IsNullOrEmpty(current.Name); current = current.Parent)
        {
            if (SupportedCultureMap.TryGetValue(current.Name, out string? parentMatch))
            {
                matched = parentMatch;
                return true;
            }
        }

        string normalized = culture.Name;
        if (normalized.Equals("zh", StringComparison.OrdinalIgnoreCase) ||
            normalized.Equals("zh-CHS", StringComparison.OrdinalIgnoreCase))
        {
            matched = "zh-Hans";
            return true;
        }

        if (normalized.Equals("zh-CHT", StringComparison.OrdinalIgnoreCase))
        {
            matched = "zh-Hant";
            return true;
        }

        if (normalized.Equals("pt", StringComparison.OrdinalIgnoreCase) ||
            normalized.StartsWith("pt-", StringComparison.OrdinalIgnoreCase))
        {
            matched = "pt-BR";
            return true;
        }

        return false;
    }
}
