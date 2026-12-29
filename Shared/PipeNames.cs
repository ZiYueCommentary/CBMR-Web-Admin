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

namespace CbmrWebAdmin.Shared;

public static class PipeNames
{
    public const string Default = "CbmrWebAdmin";

    public static string Resolve(string? pipeName)
    {
        if (string.IsNullOrWhiteSpace(pipeName))
            return Default;

        string trimmed = pipeName.Trim();
        if (trimmed.Contains('/') || trimmed.Contains('\\') || trimmed.Contains("..", StringComparison.Ordinal) ||
            trimmed.Any(char.IsControl))
        {
            throw new ArgumentException($"Invalid pipe name '{trimmed}'.", nameof(pipeName));
        }

        return trimmed;
    }
}
