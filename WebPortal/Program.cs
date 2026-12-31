// Copyright 2026 ZiYueCommentary
//
// Licensed under the Apache License, Version 2.0 (the "License");
// you may not use this file except in compliance with the License.
// You may obtain a copy of the License at
// 
//     http://www.apache.org/licenses/LICENSE-2.0
//
// Unless required by applicable law or agreed to in writing, software
// distributed under the License is distributed on an "AS IS" BASIS,
// WITHOUT WARRANTIES OR CONDITIONS OF ANY KIND, either express or implied.
// See the License for the specific language governing permissions and
// limitations under the License.

using System.Net;
using System.Text.Json;
using System.Threading.RateLimiting;
using CbmrWebAdmin.Shared;
using CbmrWebAdmin.WebPortal.Components.Account;
using CbmrWebAdmin.WebPortal.Components;
using CbmrWebAdmin.WebPortal.Data;
using Microsoft.AspNetCore.Components.Authorization;
using Microsoft.AspNetCore.Components.Server.Circuits;
using Microsoft.AspNetCore.HttpOverrides;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Localization;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;

namespace CbmrWebAdmin.WebPortal;

public class Program
{
    public static async Task Main(string[] args)
    {
        string bundledWebRoot = Path.Combine(AppContext.BaseDirectory, "wwwroot");
        WebApplicationBuilder builder = WebApplication.CreateBuilder(new WebApplicationOptions
        {
            WebRootPath = Directory.Exists(bundledWebRoot) ? bundledWebRoot : null
        });
        bool useStaticAssetEndpoints = ConfigureStaticWebAssets(builder);
        SecurityPathSettings securityPath = SecurityPathSettings.Load(builder.Configuration);
        HttpsSettings httpsSettings = HttpsSettings.Apply(builder);
        IPAddress[] knownProxies = (builder.Configuration.GetSection("ReverseProxy:KnownProxies").Get<string[]>() ?? [])
            .Select(IPAddress.Parse).ToArray();

        builder.Services.AddLocalization();
        builder.Services.AddRazorComponents()
            .AddInteractiveServerComponents();

        builder.Services.AddCascadingAuthenticationState();
        if (knownProxies.Length > 0)
        {
            builder.Services.Configure<ForwardedHeadersOptions>(options =>
            {
                options.ForwardedHeaders = ForwardedHeaders.XForwardedFor | ForwardedHeaders.XForwardedProto;
                options.ForwardLimit = 1;
                options.KnownIPNetworks.Clear();
                options.KnownProxies.Clear();
                foreach (IPAddress proxy in knownProxies)
                    options.KnownProxies.Add(proxy);
            });
        }
        builder.Services.AddRateLimiter(options =>
        {
            options.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
            options.AddPolicy("Login", context => HttpMethods.IsPost(context.Request.Method)
                ? RateLimitPartition.GetFixedWindowLimiter(context.Connection.RemoteIpAddress?.ToString() ?? "unknown",
                    _ => new FixedWindowRateLimiterOptions { PermitLimit = 20, Window = TimeSpan.FromMinutes(1) })
                : RateLimitPartition.GetNoLimiter("read"));
        });
        if (httpsSettings.Enabled || securityPath.Enabled)
        {
            builder.Services.ConfigureApplicationCookie(options =>
            {
                if (httpsSettings.Enabled)
                    options.Cookie.SecurePolicy = CookieSecurePolicy.Always;
                if (securityPath.Enabled)
                    options.Cookie.Path = securityPath.PathBase.Value;
            });
            builder.Services.AddAntiforgery(options =>
            {
                if (httpsSettings.Enabled)
                    options.Cookie.SecurePolicy = CookieSecurePolicy.Always;
                if (securityPath.Enabled)
                    options.Cookie.Path = securityPath.PathBase.Value;
            });
        }
        builder.Services.AddAuthorizationBuilder()
            .AddPolicy(AdminPermissions.Moderation, policy => policy.RequireAssertion(context => context.User.CanModerate()))
            .AddPolicy(AdminPermissions.DangerZone, policy => policy.RequireAssertion(context => context.User.CanUseDangerZone()))
            .AddPolicy(AdminPermissions.FullModeration, policy => policy.RequireAuthenticatedUser()
                .RequireAssertion(context => context.User.CanUseFullModeration()));
        builder.Services.AddScoped<IdentityRedirectManager>();
        builder.Services.AddScoped<AuthenticationStateProvider, IdentityRevalidatingAuthenticationStateProvider>();

        builder.Services.AddAuthentication(options => { options.DefaultScheme = IdentityConstants.ApplicationScheme; })
            .AddIdentityCookies();
        builder.Services.AddSingleton<PortalSessions>();
        builder.Services.ConfigureApplicationCookie(PortalSessions.ConfigureCookie);

        string rawConnectionString = builder.Configuration.GetConnectionString("DefaultConnection") ??
                                     throw new InvalidOperationException(
                                         "Connection string 'DefaultConnection' not found.");
        SqliteConnectionStringBuilder sqliteBuilder = new(rawConnectionString);
        if (!string.IsNullOrWhiteSpace(sqliteBuilder.DataSource) &&
            !sqliteBuilder.DataSource.Equals(":memory:", StringComparison.OrdinalIgnoreCase) &&
            !Path.IsPathRooted(sqliteBuilder.DataSource))
        {
            sqliteBuilder.DataSource = Path.GetFullPath(sqliteBuilder.DataSource, builder.Environment.ContentRootPath);
        }
        if (sqliteBuilder.Cache == SqliteCacheMode.Shared)
        {
            sqliteBuilder.Cache = SqliteCacheMode.Default;
        }
        if (sqliteBuilder.DefaultTimeout == 0)
        {
            sqliteBuilder.DefaultTimeout = 30;
        }
        string? dbDir = Path.GetDirectoryName(sqliteBuilder.DataSource);
        if (!string.IsNullOrEmpty(dbDir))
        {
            Directory.CreateDirectory(dbDir);
        }
        builder.Services.AddDbContext<ApplicationDbContext>(options =>
            options.UseSqlite(sqliteBuilder.ToString()));
        builder.Services.AddIdentityCore<ApplicationUser>(options =>
                options.User.AllowedUserNameCharacters = string.Empty)
            .AddErrorDescriber<LocalizedIdentityErrorDescriber>()
            .AddEntityFrameworkStores<ApplicationDbContext>()
            .AddSignInManager()
            .AddDefaultTokenProviders()
            .AddClaimsPrincipalFactory<PrimaryAdminClaimsPrincipalFactory>();

        builder.Services.AddScoped<AuditLogger>();
        builder.Services.AddScoped<CircuitCulture>();
        builder.Services.AddScoped<CircuitHandler, CircuitCultureHandler>();
        builder.Services.AddSingleton<PipeMessageQueue>();
        builder.Services.AddSingleton<ServerLocation>();
        builder.Services.AddSingleton<PipeConnectionState>();
        builder.Services.AddHostedService<PipeBackgroundService>();
        builder.Services.AddSingleton<ServerEvents>();
        builder.Services.AddHostedService<ServerEventsBackgroundService>();
        builder.Services.AddSingleton<PipeGateway>();
        builder.Services.AddSingleton<FacilityMapCache>();
        builder.Services.AddBlazorBootstrap();

        RequestLocalizationOptions localizationOptions = new RequestLocalizationOptions().SetDefaultCulture("en")
            .AddSupportedCultures(AccountPreferences.SupportedCultures)
            .AddSupportedUICultures(AccountPreferences.SupportedCultures);
        localizationOptions.RequestCultureProviders =
        [
            new CustomRequestCultureProvider(AccountPreferences.LoadForRequestAsync),
            new CustomRequestCultureProvider(AccountPreferences.ResolveAcceptLanguageAsync)
        ];

        WebApplication app = builder.Build();

        await DatabaseInitializer.InitializeAsync(app.Services);
        if (securityPath.Enabled)
            app.Logger.LogInformation("Security path enabled; portal is mounted at {SecurityPath}/.", securityPath.PathBase.Value);

        if (knownProxies.Length > 0)
            app.UseForwardedHeaders();

        securityPath.UseSecurityPath(app);

        if (!app.Environment.IsDevelopment())
            app.UseExceptionHandler("/Error");

        httpsSettings.UseHttps(app);
        if (useStaticAssetEndpoints)
            app.MapStaticAssets();
        else
            app.UseStaticFiles();

        app.UseRouting();
        app.UseRateLimiter();
        app.UseAuthentication();
        app.UseRequestLocalization(localizationOptions);
        app.UseAuthorization();
        app.UseAntiforgery();

        app.MapRazorComponents<App>().AddInteractiveServerRenderMode();

        app.MapLogoutEndpoint();

        await app.RunAsync();
    }

    private static bool ConfigureStaticWebAssets(WebApplicationBuilder builder)
    {
        string manifestPrefix = Path.Combine(AppContext.BaseDirectory, builder.Environment.ApplicationName);
        string endpointsPath = manifestPrefix + ".staticwebassets.endpoints.json";
        if (!File.Exists(endpointsPath))
            return builder.Environment.IsDevelopment();

        using FileStream manifest = File.OpenRead(endpointsPath);
        using JsonDocument document = JsonDocument.Parse(manifest);
        string? manifestType = document.RootElement.TryGetProperty("ManifestType", out JsonElement typeElement)
            ? typeElement.GetString()
            : null;

        if (manifestType == "Publish")
            return AreStaticAssetEndpointsCurrent(document.RootElement, builder.Environment.WebRootPath, null);

        string runtimePath = builder.Configuration[WebHostDefaults.StaticWebAssetsKey] ??
                             manifestPrefix + ".staticwebassets.runtime.json";
        if (!File.Exists(runtimePath))
            return false;

        using FileStream runtimeManifest = File.OpenRead(runtimePath);
        using JsonDocument runtimeDocument = JsonDocument.Parse(runtimeManifest);
        if (!runtimeDocument.RootElement.GetProperty("ContentRoots").EnumerateArray()
                .All(root => Directory.Exists(root.GetString())))
            return false;

        if (!AreStaticAssetEndpointsCurrent(document.RootElement, builder.Environment.WebRootPath, runtimeDocument.RootElement))
            return false;

        if (!builder.Environment.IsDevelopment())
            builder.WebHost.UseStaticWebAssets();
        return true;
    }

    private static bool AreStaticAssetEndpointsCurrent(JsonElement endpointsManifest, string? webRootPath, JsonElement? runtimeManifest)
    {
        if (!endpointsManifest.TryGetProperty("Endpoints", out JsonElement endpoints) ||
            endpoints.ValueKind != JsonValueKind.Array)
            return false;

        string[]? contentRoots = null;
        JsonElement runtimeRoot = default;
        if (runtimeManifest is { } runtime &&
            runtime.TryGetProperty("ContentRoots", out JsonElement rootsElement) &&
            runtime.TryGetProperty("Root", out runtimeRoot))
        {
            contentRoots = rootsElement.EnumerateArray()
                .Select(root => root.GetString() ?? string.Empty)
                .ToArray();
        }

        foreach (JsonElement endpoint in endpoints.EnumerateArray())
        {
            if (!endpoint.TryGetProperty("AssetFile", out JsonElement assetFileElement) ||
                assetFileElement.GetString() is not { Length: > 0 } assetFile)
                continue;

            long? expectedLength = GetDeclaredContentLength(endpoint);
            if (expectedLength is null)
                continue;

            if (!string.IsNullOrEmpty(webRootPath))
            {
                string webRootFile = Path.Combine(webRootPath, assetFile.Replace('/', Path.DirectorySeparatorChar));
                if (File.Exists(webRootFile) && new FileInfo(webRootFile).Length != expectedLength.Value)
                    return false;
            }

            string? resolvedPath = ResolveStaticAssetPath(assetFile, contentRoots, runtimeRoot, webRootPath);
            if (resolvedPath is null || !File.Exists(resolvedPath) || new FileInfo(resolvedPath).Length != expectedLength.Value)
                return false;
        }

        return true;
    }

    private static long? GetDeclaredContentLength(JsonElement endpoint)
    {
        if (!endpoint.TryGetProperty("ResponseHeaders", out JsonElement headers) ||
            headers.ValueKind != JsonValueKind.Array)
            return null;

        foreach (JsonElement header in headers.EnumerateArray())
        {
            if (header.TryGetProperty("Name", out JsonElement name) &&
                string.Equals(name.GetString(), "Content-Length", StringComparison.OrdinalIgnoreCase) &&
                header.TryGetProperty("Value", out JsonElement value) &&
                long.TryParse(value.GetString(), out long length))
                return length;
        }

        return null;
    }

    private static string? ResolveStaticAssetPath(string assetFile, string[]? contentRoots, JsonElement runtimeRoot, string? webRootPath)
    {
        if (contentRoots is not null && runtimeRoot.ValueKind == JsonValueKind.Object)
        {
            JsonElement current = runtimeRoot;
            bool matched = true;
            foreach (string segment in assetFile.Split('/', StringSplitOptions.RemoveEmptyEntries))
            {
                if (!current.TryGetProperty("Children", out JsonElement children) ||
                    children.ValueKind != JsonValueKind.Object ||
                    !children.TryGetProperty(segment, out current))
                {
                    matched = false;
                    break;
                }
            }

            if (matched &&
                current.TryGetProperty("Asset", out JsonElement asset) &&
                asset.ValueKind == JsonValueKind.Object &&
                asset.TryGetProperty("ContentRootIndex", out JsonElement indexElement) &&
                asset.TryGetProperty("SubPath", out JsonElement subPathElement) &&
                indexElement.TryGetInt32(out int rootIndex) &&
                rootIndex >= 0 && rootIndex < contentRoots.Length &&
                subPathElement.GetString() is { Length: > 0 } subPath)
            {
                return Path.Combine(contentRoots[rootIndex], subPath.Replace('/', Path.DirectorySeparatorChar));
            }
        }

        return string.IsNullOrEmpty(webRootPath)
            ? null
            : Path.Combine(webRootPath, assetFile.Replace('/', Path.DirectorySeparatorChar));
    }
}