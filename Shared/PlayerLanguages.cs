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

using System.Globalization;
using MessagePack;

namespace CbmrWebAdmin.Shared;

[MessagePackObject]
public sealed class PlayerLanguageResponse
{
    [Key(0)] public string Culture { get; set; } = string.Empty;
    [Key(1)] public Dictionary<string, int> TranslationProgress { get; set; } = new();
}

public static class PlayerLanguages
{
    public const string TranslationUrl = "https://weblate.ziyuesinicization.site/engage/cbmr-web-admin/";

    public static IReadOnlyList<string> Supported { get; } = Array.AsReadOnly(new[]
    {
        "en", "cs", "de", "es", "fa", "fr", "hu", "it", "ja", "ko", "pl", "pt-BR", "ru", "tr", "uk", "zh-Hans", "zh-Hant"
    });

    public static int CalculateCompletionPercent(int translated, int total)
    {
        if (total <= 0) return 100;
        if (translated <= 0) return 0;
        if (translated >= total) return 100;
        return Math.Clamp((int)Math.Round(100.0 * translated / total), 1, 99);
    }

    public static string FormatDisplayName(string culture, int? completionPercent = null)
    {
        string nativeName = CultureInfo.GetCultureInfo(culture).NativeName;
        return completionPercent is { } percent ? $"{nativeName} ({percent}%)" : nativeName;
    }
}
