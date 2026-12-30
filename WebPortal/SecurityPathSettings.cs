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

namespace CbmrWebAdmin.WebPortal;

public sealed class SecurityPathSettings
{
    public const string ConfigKey = "SecurityPath";

    private SecurityPathSettings(PathString pathBase)
    {
        PathBase = pathBase;
    }

    public PathString PathBase { get; }
    public bool Enabled => PathBase.HasValue;
    public string BaseHref => Enabled ? $"{PathBase.Value}/" : "/";

    public static SecurityPathSettings Load(IConfiguration configuration) =>
        Parse(configuration[ConfigKey]);

    public static SecurityPathSettings Parse(string? rawValue)
    {
        if (string.IsNullOrWhiteSpace(rawValue))
            return new SecurityPathSettings(PathString.Empty);

        string trimmed = rawValue.Trim().Trim('/');
        if (trimmed.Length == 0)
            throw new InvalidOperationException(
                $"Configuration '{ConfigKey}' must contain at least one path segment, or be left empty to disable.");

        string[] segments = trimmed.Split('/');
        foreach (string segment in segments)
        {
            if (segment.Length == 0 || segment is "." or ".." ||
                segment.Any(ch => char.IsControl(ch) || char.IsWhiteSpace(ch) || ch is '\\' or '?' or '#' or '%'))
            {
                throw new InvalidOperationException(
                    $"Configuration '{ConfigKey}' contains an invalid path segment: '{rawValue}'.");
            }
        }

        return new SecurityPathSettings(new PathString("/" + string.Join('/', segments)));
    }

    public void UseSecurityPath(WebApplication app)
    {
        if (!Enabled)
            return;

        string prefix = PathBase.Value!;
        app.Use(async (context, next) =>
        {
            string requestPath = context.Request.Path.Value ?? string.Empty;
            bool matched = requestPath.StartsWith(prefix, StringComparison.Ordinal) &&
                           (requestPath.Length == prefix.Length || requestPath[prefix.Length] == '/');
            if (!matched)
            {
                context.Response.StatusCode = StatusCodes.Status404NotFound;
                return;
            }

            if (requestPath.Length == prefix.Length &&
                (HttpMethods.IsGet(context.Request.Method) || HttpMethods.IsHead(context.Request.Method)))
            {
                string redirectTarget = (context.Request.PathBase.Value ?? string.Empty) + prefix + "/" +
                                        context.Request.QueryString.Value;
                context.Response.Redirect(redirectTarget, permanent: false);
                return;
            }

            PathString originalPathBase = context.Request.PathBase;
            PathString originalPath = context.Request.Path;
            try
            {
                context.Request.PathBase = originalPathBase.Add(PathBase);
                context.Request.Path = requestPath.Length == prefix.Length
                    ? new PathString("/")
                    : new PathString(requestPath[prefix.Length..]);
                await next();
            }
            finally
            {
                context.Request.PathBase = originalPathBase;
                context.Request.Path = originalPath;
            }
        });
    }
}
